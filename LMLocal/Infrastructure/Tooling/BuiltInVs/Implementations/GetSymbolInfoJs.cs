using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Js;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;
using Newtonsoft.Json;
using static LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.VsSolutionFilesScanner;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Tool for retrieving navigation information about a JavaScript symbol: declarations, calls/references, imports and the import chain.
    /// </summary>
    internal interface IGetSymbolInfoJs : IBuiltInTool
    {
    }

    internal class GetSymbolInfoJs : IGetSymbolInfoJs
    {
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly IVsSolutionFilesScanner _solutionFilesScanner;
        private readonly ISearchResultCache _searchCache;
        private readonly IFileSystem _fileSystem;
        private readonly IMissingFileHint _missingFileHint;
        private readonly IJsConfigResolver _configResolver;
        private readonly IToolPathResolver _toolPathResolver;

        private const int MaxTotalReferences = 5000;
        private const int DefaultPageSize = 50;
        private const int MaxPageSize = 200;
        private const int MaxDefinitions = 100;
        private const int MaxFilesToScan = 1500;
        private const long MaxFileSizeBytes = 1024 * 1024; // 1 MB
        private const int DefaultMaxDepth = 2;
        private const int MinSymbolNameLength = 3;
        private const int MaxParseCandidates = 200;
        private const int MaxChainParses = 50;
        private const int MaxConfigRoots = 100;

        private const string FolderListingTruncatedNote = "The open folder listing stopped at its file limit, so not all files were examined; some symbols or references may be missing. Pass file_path to check a specific file.";

        private const string FilesLimitNote = "The search was limited: only the first 1500 files of the workspace were scanned, so definitions or references in the rest of the workspace may be missing. Pass file_path to check a specific file.";

        private const string CandidateLimitNote = "The search was limited: only the first 200 files that contain the symbol were parsed, so definitions or references in other files may be missing. Pass file_path to check a specific file.";

        private static readonly string[] DefaultExtensions = { ".js", ".mjs", ".cjs" };

        public string ToolName => "get_symbol_info_js";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public GetSymbolInfoJs(
            IWorkspaceContext workspace,
            IPathResolver pathResolver,
            IVsSolutionFilesScanner solutionFilesScanner,
            ISearchResultCache searchCache,
            IFileSystem fileSystem,
            IJsConfigResolver configResolver,
            IMissingFileHint missingFileHint = null,
            IToolPathResolver toolPathResolver = null)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _solutionFilesScanner = solutionFilesScanner ?? throw new ArgumentNullException(nameof(solutionFilesScanner));
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _configResolver = configResolver ?? throw new ArgumentNullException(nameof(configResolver));
            _missingFileHint = missingFileHint ?? new MissingFileHint(pathResolver, fileSystem);
            _toolPathResolver = toolPathResolver ?? new ToolPathResolver(pathResolver, fileSystem, _missingFileHint);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Retrieves navigation information for a JavaScript symbol: direct declarations (file, line, column, declaration type), calls/references (file, line, line text, context), the definition chain (forward through imports) and importers (backward references). Results are grouped by file. Supports only .js, .mjs, .cjs. Without 'file_path', scans the files of the open workspace (solution): the files of the projects when a solution is open, and all files of the folder when a folder is open. Use when the symbol is known. Symbol_name must be at least 3 characters. References limited to 5000, paginated by page size (default 50). Lines are 1-indexed. An empty definitions array does not establish that the symbol has no definition. When definitions is empty but definition_chain contains files, those files identify locations that may contain the definition and should be inspected to resolve the definition. Independent: several calls can go in one response.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { "symbol_name", new ToolDetails { Type = "string", Description = "The name of the symbol to search for (case-insensitive). Minimum 3 characters." } },
                        { "file_path", new ToolDetails { Type = "string", Description = "Limit search to a specific file (relative or absolute path). When set, only that file is scanned (real scope), no full-workspace (solution) scan." } },
                        { "include_references", new ToolDetails { Type = "boolean", Description = "Whether to include calls/references. Default true." } },
                        { "max_references", new ToolDetails { Type = "integer", Description = "Number of references per page (page size). Default 50, max 200." } },
                        { "page_token", new ToolDetails { Type = "string", Description = "The value of next_page_token from the previous response, copied exactly; never a value that no response returned. The page is taken from that result, so symbol_name and file_path may be left out. Pass 'last' (together with the same symbol_name and file_path) to get the last page of references, 'first' for the first." } }
                    },
                    Required = new List<string>()
                }
            };
        }

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            int cacheVersion = _searchCache.Version;

            try
            {
                var selection = PageSelection.From(parameters);
                if (selection.Error != null)
                    return Error(selection.Error, null);

                if (selection.IsCursor)
                {
                    JsSymbolInfoResponse entry = null;
                    bool found = _searchCache.TryGetById(selection.Id, out CachedToolResults<JsSymbolInfoResponse> byId)
                        && (entry = byId.AllResults?.FirstOrDefault()) != null;
                    string entrySymbol = found ? (byId.Subject ?? entry.SymbolName) : null;
                    string callName = parameters != null && parameters.TryGetValue("symbol_name", out object nameObj) && nameObj is string ns && !string.IsNullOrWhiteSpace(ns) ? ns.Trim() : null;
                    selection.Resolve(found, found && (callName == null || entrySymbol == null || string.Equals(callName, entrySymbol, StringComparison.OrdinalIgnoreCase)));

                    if (selection.UseEntry)
                    {
                        int entryPageSize = ReadPageSize(parameters);
                        return BuildResponse(entry, selection.Offset(entryPageSize, entry.References?.Count ?? 0), entryPageSize, selection.Id, CombineNotes(selection.Warning, found ? byId.Note : null));
                    }
                }

                var (symbolName, filePathParam, includeReferences, pageSize, _, error) =
                                    ExtractAndValidateParameters(parameters);
                if (!string.IsNullOrEmpty(error))
                    return Error(selection.WithPagingHint(error), symbolName);

                var workspace = _workspace.Current;
                if (!workspace.IsOpen)
                    return Error(WorkspaceMessages.NothingOpen, symbolName);

                string solutionDir = workspace.RootDirectory;

                string targetFilePath = null;
                string pathNote = null;
                if (!string.IsNullOrEmpty(filePathParam))
                {
                    ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                        filePathParam, "file_path", ToolPathKind.File, true, solutionDir, cancellationToken).ConfigureAwait(false);
                    if (!resolved.Success)
                        return Error(resolved.Error, symbolName);

                    targetFilePath = resolved.AbsolutePath;
                    pathNote = resolved.Note;
                }

                string warning = CombineNotes(selection.Warning, pathNote);

                var filter = new EnumerateSolutionFilesFilter
                {
                    ExtensionFilter = string.Join(",", DefaultExtensions),
                    ReturnRelative = false,
                    Limit = MaxFilesToScan + 1,
                    IncludeProjects = true
                };

                List<string> allFiles = null;
                bool filesLimitReached = false;
                bool folderListingTruncated = false;
                if (targetFilePath == null)
                {
                    var listings = await _solutionFilesScanner.EnumerateWorkspaceFilesAsync(workspace, new[] { filter }, cancellationToken).ConfigureAwait(false);
                    allFiles = listings[0].Files.ToList();
                    filesLimitReached = TrimToLimit(allFiles, MaxFilesToScan);
                    if (filesLimitReached)
                        InternalLogger.Warn($"{ToolName}: file limit of {MaxFilesToScan} reached for '{symbolName}'.");

                    folderListingTruncated = listings[0].IsTruncated;
                }

                var roots = new List<string>();
                if (targetFilePath != null)
                {
                    string dir = Path.GetDirectoryName(targetFilePath);
                    if (!string.IsNullOrEmpty(dir))
                        roots.Add(dir);
                }
                else if (allFiles != null)
                {
                    var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in allFiles)
                    {
                        string dir = Path.GetDirectoryName(f);
                        if (string.IsNullOrEmpty(dir) || !seenDirs.Add(dir))
                            continue;
                        roots.Add(dir);
                        if (roots.Count >= MaxConfigRoots)
                            break;
                    }
                }

                var config = _configResolver.Load(solutionDir, roots);
                string configHash = config?.ConfigHash ?? "";
                string configFilePath = config?.ConfigFilePath ?? "";

                string cacheKey = BuildCacheKey(symbolName, filePathParam, includeReferences, configHash, configFilePath);
                if (_searchCache.TryGet(cacheKey, cacheVersion, out CachedToolResults<JsSymbolInfoResponse> cached))
                {
                    var cachedInfo = cached.AllResults.FirstOrDefault();
                    if (cachedInfo != null)
                    {
                        return BuildResponse(cachedInfo, selection.Offset(pageSize, cachedInfo.References?.Count ?? 0), pageSize, _searchCache.GetId(cacheKey, cacheVersion), CombineNotes(warning, cached.Note));
                    }
                }

                var (fullResult, candidateLimitReached) = await ExecuteCoreAsync(symbolName, targetFilePath, includeReferences, solutionDir, config, allFiles, workspace.Kind == WorkspaceKind.Folder, cancellationToken);
                if (!fullResult.Success)
                    return fullResult;

                string limitNote = BuildLimitNote(filesLimitReached, folderListingTruncated, candidateLimitReached);

                var cacheEntry = new CachedToolResults<JsSymbolInfoResponse>
                {
                    AllResults = new List<JsSymbolInfoResponse> { fullResult },
                    ItemsScanned = 1,
                    Note = limitNote,
                    Subject = symbolName
                };
                _searchCache.Set(cacheKey, cacheVersion, cacheEntry);

                return BuildResponse(fullResult, selection.Offset(pageSize, fullResult.References?.Count ?? 0), pageSize, _searchCache.GetId(cacheKey, cacheVersion), CombineNotes(warning, limitNote));
            }
            catch (OperationCanceledException)
            {
                return Error("Operation was cancelled.", null);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetSymbolInfoJs: unexpected error", ex);
                return Error(ex.Message, null);
            }
        }

        /// <summary>max_references as the page size, clamped to 1..MaxPageSize; the single source for the request and the cached page.</summary>
        private static int ReadPageSize(Dictionary<string, object> parameters)
        {
            return ToolParameter.GetClampedInt(parameters, "max_references", DefaultPageSize, 1, MaxPageSize);
        }

        /// <summary>Joins the note of the call with the stored note of the result set; a null or empty part adds nothing.</summary>
        internal static string CombineNotes(string note, string addition)
        {
            if (string.IsNullOrEmpty(addition))
                return note;
            return string.IsNullOrEmpty(note) ? addition : note + " " + addition;
        }

        /// <summary>Note of a partial search: the workspace files, the walk of the open folder and the files parsed for the symbol each have their own limit.</summary>
        internal static string BuildLimitNote(bool filesLimitReached, bool folderListingTruncated, bool candidateLimitReached)
        {
            string note = filesLimitReached ? FilesLimitNote : null;
            note = CombineNotes(note, folderListingTruncated ? FolderListingTruncatedNote : null);
            return CombineNotes(note, candidateLimitReached ? CandidateLimitNote : null);
        }

        private JsSymbolInfoResponse BuildResponse(JsSymbolInfoResponse fullResult, int skip, int pageSize, string cacheId, string warning)
        {
            var pagedRefs = fullResult.References?.Skip(skip).Take(pageSize).ToList() ?? new List<JsReferenceItem>();
            int totalReferences = fullResult.References?.Count ?? 0;
            string nextToken = ToolPagination.NextToken(skip + pagedRefs.Count, totalReferences, cacheId);

            return new JsSymbolInfoResponse
            {
                Success = true,
                SymbolName = fullResult.SymbolName,
                Definitions = fullResult.Definitions ?? new List<JsDefinitionItem>(),
                References = pagedRefs,
                Files = BuildFileGroups(fullResult.Definitions ?? new List<JsDefinitionItem>(), pagedRefs, fullResult.Importers ?? new List<JsImporterLink>()),
                TotalReferences = totalReferences,
                Showing = ToolPagination.Describe(skip, pagedRefs.Count, totalReferences, pageSize),
                NextPageToken = nextToken,
                HasMoreResults = nextToken != null || fullResult.HasMoreResults,
                DefinitionChain = fullResult.DefinitionChain ?? new List<JsImportChainLink>(),
                Importers = fullResult.Importers ?? new List<JsImporterLink>(),
                Warning = warning
            };
        }

        internal static List<JsFileGroup> BuildFileGroups(
                    List<JsDefinitionItem> definitions,
                    List<JsReferenceItem> references,
                    List<JsImporterLink> importers)
        {
            var groups = new Dictionary<string, JsFileGroup>(StringComparer.OrdinalIgnoreCase);

            foreach (var def in definitions)
            {
                if (string.IsNullOrEmpty(def.FilePath))
                    continue;

                if (!groups.TryGetValue(def.FilePath, out var group))
                {
                    group = new JsFileGroup
                    {
                        FilePath = def.FilePath,
                        Definitions = new List<JsDefinitionItem>(),
                        References = new List<JsReferenceItem>()
                    };
                    groups[def.FilePath] = group;
                }

                group.Definitions.Add(def);
            }

            foreach (var reference in references)
            {
                if (string.IsNullOrEmpty(reference.FilePath))
                    continue;

                if (!groups.TryGetValue(reference.FilePath, out var group))
                {
                    group = new JsFileGroup
                    {
                        FilePath = reference.FilePath,
                        Definitions = new List<JsDefinitionItem>(),
                        References = new List<JsReferenceItem>()
                    };
                    groups[reference.FilePath] = group;
                }

                group.References.Add(reference);
            }

            foreach (var importer in importers)
            {
                if (string.IsNullOrEmpty(importer.FilePath))
                    continue;

                if (!groups.TryGetValue(importer.FilePath, out var group))
                {
                    group = new JsFileGroup
                    {
                        FilePath = importer.FilePath,
                        Definitions = new List<JsDefinitionItem>(),
                        References = new List<JsReferenceItem>()
                    };
                    groups[importer.FilePath] = group;
                }

                if (string.IsNullOrEmpty(group.ImportSource))
                    group.ImportSource = importer.ImportSource;
            }

            return groups.Values.ToList();
        }

        internal async Task<(JsSymbolInfoResponse Response, bool CandidateLimitReached)> ExecuteCoreAsync(
            string symbolName,
            string targetFilePath,
            bool includeReferences,
            string solutionDir,
            JsConfig config,
            List<string> allFiles,
            bool folderWorkspace,
            CancellationToken cancellationToken)
        {
            try
            {
                bool candidateLimitReached = false;
                var parseResults = new ConcurrentDictionary<string, JsFileParseResult>(StringComparer.OrdinalIgnoreCase);

                var candidates = new List<ParseCandidate>();
                var candidatePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (targetFilePath != null)
                {
                    string content = await ReadFileContentSafeAsync(targetFilePath, cancellationToken);
                    if (content != null)
                        candidates.Add(new ParseCandidate { FilePath = targetFilePath, Text = content });
                }
                else if (allFiles != null)
                {
                    for (int i = 0; i < allFiles.Count; i++)
                    {
                        string filePath = allFiles[i];
                        cancellationToken.ThrowIfCancellationRequested();

                        if (folderWorkspace ? SourceFileFilter.IsExcludedFile(Path.GetFileName(filePath)) : SourceFileFilter.ShouldExclude(filePath, solutionDir))
                            continue;

                        string content = await ReadFileContentSafeAsync(filePath, cancellationToken);
                        if (content == null)
                            continue;

                        if (content.IndexOf(symbolName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (!candidatePaths.Add(filePath))
                                continue;

                            candidates.Add(new ParseCandidate { FilePath = filePath, Text = content });
                            if (candidates.Count >= MaxParseCandidates)
                            {
                                candidateLimitReached = i < allFiles.Count - 1;
                                InternalLogger.Warn($"GetSymbolInfoJs: candidate limit {MaxParseCandidates} reached for '{symbolName}', stopping scan.");
                                break;
                            }
                        }
                    }
                }

                int maxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount);
                using (var semaphore = new SemaphoreSlim(maxDegreeOfParallelism))
                {
                    var parseTasks = candidates.Select(async candidate =>
                    {
                        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            string content = candidate.Text;
                            candidate.Text = null;

                            var result = new JsFileParser().Parse(candidate.FilePath, content, symbolName);
                            if (result != null)
                                parseResults.TryAdd(candidate.FilePath, result);
                        }
                        finally
                        {
                            semaphore.Release();
                        }
                    });

                    await Task.WhenAll(parseTasks).ConfigureAwait(false);
                }

                var allDefinitions = new List<JsDefinitionItem>();
                var seenLocations = new HashSet<string>(StringComparer.Ordinal);

                foreach (var kvp in parseResults)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    foreach (var decl in kvp.Value.Declarations)
                    {
                        if (!string.Equals(decl.Name, symbolName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string locationKey = $"{kvp.Key}:{decl.Line}:{decl.Column}";
                        if (!seenLocations.Add(locationKey))
                            continue;

                        allDefinitions.Add(new JsDefinitionItem
                        {
                            FilePath = ToRelativePath(kvp.Key, solutionDir),
                            Line = decl.Line,
                            Column = decl.Column,
                            DeclarationType = decl.DeclarationType,
                            SymbolKind = decl.SymbolKind
                        });

                        if (allDefinitions.Count >= MaxDefinitions)
                            break;
                    }
                    if (allDefinitions.Count >= MaxDefinitions)
                        break;
                }

                var response = new JsSymbolInfoResponse
                {
                    Success = true,
                    SymbolName = symbolName,
                    Definitions = allDefinitions,
                    References = new List<JsReferenceItem>(),
                    Files = new List<JsFileGroup>(),
                    TotalReferences = 0,
                    NextPageToken = null,
                    HasMoreResults = false,
                    DefinitionChain = new List<JsImportChainLink>(),
                    Importers = new List<JsImporterLink>()
                };

                response.DefinitionChain = BuildDefinitionChain(symbolName, parseResults, config, solutionDir, DefaultMaxDepth, cancellationToken);

                if (includeReferences)
                {
                    var allRefItems = new List<JsReferenceItem>();
                    var seenRefs = new HashSet<string>(StringComparer.Ordinal);
                    bool hasMoreResults = false;
                    int totalRefs = 0;

                    foreach (var kvp in parseResults)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        foreach (var call in kvp.Value.Calls)
                        {
                            if (!string.Equals(call.Name, symbolName, StringComparison.OrdinalIgnoreCase))
                                continue;

                            string refKey = $"{kvp.Key}:{call.LineNumber}:{call.Column}:{call.Context}";
                            if (!seenRefs.Add(refKey))
                                continue;

                            string importSource = null;
                            if (kvp.Value.Imports.TryGetValue(symbolName, out string src))
                                importSource = src;

                            allRefItems.Add(new JsReferenceItem
                            {
                                FilePath = ToRelativePath(kvp.Key, solutionDir),
                                AbsolutePath = kvp.Key,
                                LineNumber = call.LineNumber,
                                LineText = call.LineText,
                                Context = call.Context,
                                ImportSource = importSource,
                                ObjectName = call.ObjectName,
                                IsComputed = call.IsComputed
                            });

                            totalRefs++;
                            if (totalRefs >= MaxTotalReferences)
                            {
                                hasMoreResults = true;
                                break;
                            }
                        }
                        if (hasMoreResults) break;
                    }

                    foreach (var kvp in parseResults)
                    {
                        var match = kvp.Value.ImportRecords.FirstOrDefault(rec =>
                            string.Equals(rec.ImportedName, symbolName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(rec.LocalName, symbolName, StringComparison.OrdinalIgnoreCase));

                        if (match == null)
                            continue;

                        response.Importers.Add(new JsImporterLink
                        {
                            FilePath = ToRelativePath(kvp.Key, solutionDir),
                            ImportSource = match.Source
                        });
                    }

                    response.References = allRefItems;
                    response.TotalReferences = totalRefs;
                    response.HasMoreResults = hasMoreResults;
                }

                response.Files = BuildFileGroups(allDefinitions, response.References, response.Importers);

                return (response, candidateLimitReached);
            }
            catch (OperationCanceledException)
            {
                return (Error("Operation was cancelled.", symbolName), false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetSymbolInfoJs: ExecuteCoreAsync error", ex);
                return (Error(ex.Message, symbolName), false);
            }
        }

        /// <summary>One file queued for parsing; the text is cleared once the file has been parsed, so a finished candidate does not keep its source alive.</summary>
        private sealed class ParseCandidate
        {
            public string FilePath { get; set; }
            public string Text { get; set; }
        }

        private async Task<string> ReadFileContentSafeAsync(string filePath, CancellationToken cancellationToken)
        {
            if (!_fileSystem.FileExists(filePath))
            {
                InternalLogger.Warn($"GetSymbolInfoJs: file not found: '{filePath}'");
                return null;
            }

            try
            {
                var (length, _) = _fileSystem.GetFileInfo(filePath);
                if (length > MaxFileSizeBytes)
                {
                    InternalLogger.Warn($"GetSymbolInfoJs: skipping large file '{filePath}' ({length} bytes)");
                    return null;
                }

                return await _fileSystem.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"GetSymbolInfoJs: error reading '{filePath}'", ex);
                return null;
            }
        }

        /// <summary>
        /// Builds the definition chain (forward). Starts from every parsed file that uses or imports the symbol and follows the module imports (via ResolveModule) to the defining module, up to max_depth.
        /// </summary>
        private List<JsImportChainLink> BuildDefinitionChain(
            string symbolName,
            ConcurrentDictionary<string, JsFileParseResult> parseResults,
            JsConfig config,
            string solutionDir,
            int maxDepth,
            CancellationToken cancellationToken)
        {
            var chain = new List<JsImportChainLink>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(string FilePath, int Depth, string ImportSource)>();
            int onDemandParses = 0;

            foreach (var kvp in parseResults)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool uses = kvp.Value.Calls.Any(call => string.Equals(call.Name, symbolName, StringComparison.OrdinalIgnoreCase));
                if (!uses)
                {
                    uses = kvp.Value.ImportRecords.Any(rec =>
                        string.Equals(rec.ImportedName, symbolName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(rec.LocalName, symbolName, StringComparison.OrdinalIgnoreCase));
                }

                if (uses && visited.Add(kvp.Key))
                    queue.Enqueue((kvp.Key, 0, null));
            }

            while (queue.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var (filePath, depth, importSource) = queue.Dequeue();
                if (depth > maxDepth)
                    continue;

                chain.Add(new JsImportChainLink
                {
                    FilePath = ToRelativePath(filePath, solutionDir),
                    Depth = depth,
                    ImportSource = importSource
                });

                if (depth >= maxDepth)
                    continue;

                if (!parseResults.TryGetValue(filePath, out var parse))
                {
                    if (onDemandParses >= MaxChainParses)
                        continue;
                    onDemandParses++;

                    try
                    {
                        if (!_fileSystem.FileExists(filePath))
                            continue;

                        var (length, _) = _fileSystem.GetFileInfo(filePath);
                        if (length > MaxFileSizeBytes)
                            continue;

                        string content = _fileSystem.ReadAllText(filePath);
                        parse = new JsFileParser().Parse(filePath, content, symbolName);
                        if (parse == null)
                            continue;
                        parseResults.TryAdd(filePath, parse);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Warn($"GetSymbolInfoJs: error parsing '{filePath}' during chain build", ex);
                        continue;
                    }
                }

                foreach (var rec in parse.ImportRecords)
                {
                    bool matches = string.Equals(rec.ImportedName, symbolName, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(rec.LocalName, symbolName, StringComparison.OrdinalIgnoreCase);
                    if (!matches)
                        continue;

                    string resolved = _configResolver.ResolveModule(rec.Source, filePath, config);
                    if (resolved != null && visited.Add(resolved))
                        queue.Enqueue((resolved, depth + 1, rec.Source));
                }
            }

            return chain;
        }

        private string ToRelativePath(string absolutePath, string solutionDir)
        {
            if (_pathResolver.TryGetRelativePath(absolutePath, solutionDir, out string rel))
                return rel;
            return absolutePath;
        }

        private string BuildCacheKey(string symbolName, string filePath, bool includeReferences, string configHash, string configFilePath)
        {
            return $"get_symbol_info_js:{symbolName}:{filePath ?? ""}:{includeReferences}:{configHash}:{configFilePath ?? ""}";
        }

        internal static (string symbolName, string filePath, bool includeReferences, int pageSize, string pageToken, string error) ExtractAndValidateParameters(Dictionary<string, object> parameters)
        {
            if (parameters == null)
                return (null, null, true, DefaultPageSize, null, "Parameters are required.");

            if (!parameters.TryGetValue("symbol_name", out object symbolObj) || !(symbolObj is string symbolName))
                return (null, null, true, DefaultPageSize, null, "Parameter 'symbol_name' is required and must be a string.");

            if (string.IsNullOrWhiteSpace(symbolName))
                return (null, null, true, DefaultPageSize, null, "Parameter 'symbol_name' cannot be empty.");

            if (symbolName.Trim().Length < MinSymbolNameLength)
                return (null, null, true, DefaultPageSize, null, $"Parameter 'symbol_name' must be at least {MinSymbolNameLength} characters.");

            symbolName = symbolName.Trim();

            string filePath = null;
            if (parameters.TryGetValue("file_path", out object fpObj) && fpObj != null)
            {
                string filePathTypeError = ToolPathResolver.ValidateScalarValue(fpObj, "file_path");
                if (filePathTypeError != null)
                    return (null, null, true, DefaultPageSize, null, filePathTypeError);

                if (ToolParameter.Unwrap(fpObj) is string fpText && fpText.Length > 0)
                    filePath = fpText;
            }

            ParameterStatus includeStatus = ToolParameter.ReadBool(parameters, "include_references", out bool includeReferences);
            if (includeStatus != ParameterStatus.Valid)
                includeReferences = true;

            int pageSize = ReadPageSize(parameters);

            string pageToken = ToolPagination.ReadToken(parameters);

            return (symbolName, filePath, includeReferences, pageSize, pageToken, null);
        }

        private static JsSymbolInfoResponse Error(string message, string symbolName)
        {
            return new JsSymbolInfoResponse
            {
                Success = false,
                ErrorMessage = message,
                SymbolName = symbolName ?? "",
                Definitions = new List<JsDefinitionItem>(),
                References = new List<JsReferenceItem>(),
                Files = new List<JsFileGroup>(),
                TotalReferences = 0,
                NextPageToken = null,
                HasMoreResults = false,
                DefinitionChain = new List<JsImportChainLink>(),
                Importers = new List<JsImporterLink>()
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            var symbolName = parameters?.TryGetValue("symbol_name", out var s) == true ? s?.ToString() : "";
            var filePath = parameters?.TryGetValue("file_path", out var f) == true ? f?.ToString() : null;
            if (!string.IsNullOrEmpty(filePath))
                return $"Getting JS symbol info for '{symbolName}' in '{filePath}'... ";
            return $"Getting JS symbol info for '{symbolName}'... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is JsSymbolInfoResponse resp)
            {
                if (!resp.Success)
                    return $"Failed: {resp.ErrorMessage}";

                int definitions = resp.Definitions?.Count ?? 0;
                int pageRefs = resp.References?.Count ?? 0;
                string msg = definitions > 0
                    ? $"{definitions} {Pluralizer.Pluralize(definitions, "definition", "definitions")} found"
                    : string.Empty;

                if (pageRefs > 0 || resp.TotalReferences > 0)
                    msg += (msg.Length > 0 ? ", " : "") + $"{pageRefs} {Pluralizer.Pluralize(pageRefs, "reference", "references")}";

                if (resp.TotalReferences > 0 && pageRefs < resp.TotalReferences)
                    msg += $" (total: {resp.TotalReferences} {Pluralizer.Pluralize(resp.TotalReferences, "reference", "references")})";

                return msg.Length > 0 ? msg + "." : "No results found.";
            }
            return "JS symbol info retrieval completed.";
        }

        #region DTOs

        public class JsDefinitionItem
        {
            [JsonIgnore]
            public string FilePath { get; set; }
            [JsonProperty("line")]
            public int Line { get; set; }
            [JsonProperty("column")]
            public int Column { get; set; }
            [JsonProperty("declaration_type")]
            public string DeclarationType { get; set; }
            [JsonProperty("symbol_kind")]
            public string SymbolKind { get; set; }
        }

        public class JsReferenceItem
        {
            [JsonIgnore]
            public string FilePath { get; set; }
            [JsonIgnore]
            public string AbsolutePath { get; set; }
            [JsonProperty("line")]
            public int LineNumber { get; set; }
            [JsonProperty("text")]
            public string LineText { get; set; }
            [JsonProperty("context")]
            public string Context { get; set; }
            [JsonProperty("import_source", NullValueHandling = NullValueHandling.Ignore)]
            public string ImportSource { get; set; }
            [JsonProperty("object_name", NullValueHandling = NullValueHandling.Ignore)]
            public string ObjectName { get; set; }
            [JsonProperty("is_computed")]
            public bool IsComputed { get; set; }
        }

        public class JsFileGroup
        {
            [JsonProperty("file_path")]
            public string FilePath { get; set; }
            [JsonProperty("definitions")]
            public List<JsDefinitionItem> Definitions { get; set; }
            [JsonProperty("references")]
            public List<JsReferenceItem> References { get; set; }
            [JsonProperty("import_source", NullValueHandling = NullValueHandling.Ignore)]
            public string ImportSource { get; set; }
        }

        public class JsImportChainLink
        {
            [JsonProperty("file_path")]
            public string FilePath { get; set; }
            [JsonProperty("depth")]
            public int Depth { get; set; }
            [JsonProperty("import_source", NullValueHandling = NullValueHandling.Ignore)]
            public string ImportSource { get; set; }
        }

        public class JsImporterLink
        {
            [JsonProperty("file_path")]
            public string FilePath { get; set; }
            [JsonProperty("import_source", NullValueHandling = NullValueHandling.Ignore)]
            public string ImportSource { get; set; }
        }

        public class JsSymbolInfoResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }
            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
            [JsonProperty("symbol_name")]
            public string SymbolName { get; set; }
            [JsonIgnore]
            public List<JsDefinitionItem> Definitions { get; set; }
            [JsonIgnore]
            public List<JsReferenceItem> References { get; set; }
            [JsonProperty("files")]
            public List<JsFileGroup> Files { get; set; }
            [JsonProperty("total_references")]
            public int TotalReferences { get; set; }
            /// <summary>Which page this is: "page 2 of 3". Only data.</summary>
            [JsonProperty("showing", NullValueHandling = NullValueHandling.Ignore)]
            public string Showing { get; set; }
            [JsonProperty("next_page_token", NullValueHandling = NullValueHandling.Ignore)]
            public string NextPageToken { get; set; }
            [JsonProperty("has_more_results")]
            public bool HasMoreResults { get; set; }
            [JsonProperty("definition_chain")]
            public List<JsImportChainLink> DefinitionChain { get; set; }
            [JsonProperty("importers")]
            public List<JsImporterLink> Importers { get; set; }
            /// <summary>Set when the page_token could not be used as given.</summary>
            [JsonProperty("warning", NullValueHandling = NullValueHandling.Ignore)]
            public string Warning { get; set; }
        }

        #endregion
    }
}
