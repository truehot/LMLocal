using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>One parameter of a declaration.</summary>
    internal class ParameterInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; }
        [JsonProperty("type")]
        public string Type { get; set; }
    }

    /// <summary>One declaration site of a symbol.</summary>
    internal class DefinitionItem
    {
        [JsonProperty("file_path")]
        public string FilePath { get; set; }
        [JsonIgnore]
        public string AbsolutePath { get; set; }
        [JsonProperty("line")]
        public int Line { get; set; }
        /// <summary>Text of <see cref="Line"/>, trimmed: the first line of the declaration (an attribute line when the declaration has attributes).</summary>
        [JsonProperty("text", NullValueHandling = NullValueHandling.Ignore)]
        public string LineText { get; set; }
        /// <summary>Last line of the declaration syntax: the closing brace of a body, or the ';' line of an expression-bodied or body-less member.</summary>
        [JsonProperty("end_line")]
        public int EndLine { get; set; }
        [JsonProperty("column")]
        public int Column { get; set; }
        [JsonProperty("symbol_kind")]
        public string SymbolKind { get; set; }
        [JsonProperty("full_signature")]
        public string FullSignature { get; set; }
        [JsonProperty("containing_namespace")]
        public string ContainingNamespace { get; set; }
        [JsonProperty("modifiers")]
        public string Modifiers { get; set; }
        [JsonProperty("parameters", NullValueHandling = NullValueHandling.Ignore)]
        public List<ParameterInfo> Parameters { get; set; }
        /// <summary>The declaration has an implementation: picks <see cref="SymbolInfoResponse.Definition"/>. Not sent to the model.</summary>
        [JsonIgnore]
        public bool HasBody { get; set; }
    }

    /// <summary>Lines of one file that use the symbol, in the order of the references.</summary>
    internal class ReferenceFileGroup
    {
        [JsonProperty("file_path")]
        public string FilePath { get; set; }
        [JsonProperty("lines")]
        public List<int> Lines { get; set; }
    }

    /// <summary>One usage of a symbol.</summary>
    internal class ReferenceItem
    {
        [JsonProperty("file_path")]
        public string FilePath { get; set; }
        [JsonIgnore]
        public string AbsolutePath { get; set; }
        [JsonProperty("line")]
        public int LineNumber { get; set; }
        [JsonProperty("text")]
        public string LineText { get; set; }
        [JsonProperty("symbol_full_name")]
        public string SymbolFullName { get; set; }
        [JsonProperty("symbol_kind")]
        public string SymbolKind { get; set; }
    }

    /// <summary>Entry of the search cache: the definitions and references of one looked-up symbol.</summary>
    internal class SymbolInfo
    {
        public List<DefinitionItem> Definitions { get; set; } = new List<DefinitionItem>();
        public List<ReferenceItem> References { get; set; } = new List<ReferenceItem>();
        public bool HasMoreResults { get; set; }
        /// <summary>The symbol this entry belongs to: a cursor page_token finds the entry by id and needs no symbol_name.</summary>
        public string SymbolName { get; set; }
        /// <summary>Whose references these are when several symbols share the name; returned with every page.</summary>
        public string Note { get; set; }
    }

    /// <summary>Response of get_symbol_info: the definitions of one symbol and one page of its references.</summary>
    internal class SymbolInfoResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }
        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }
        [JsonProperty("symbol_name")]
        public string SymbolName { get; set; }
        [JsonProperty("definitions")]
        public List<DefinitionItem> Definitions { get; set; }
        /// <summary>The first declaration with a body, else the first one: an interface declaration first in the list sent gemma to read it instead of the implementation (A1.30).</summary>
        [JsonProperty("definition", NullValueHandling = NullValueHandling.Ignore)]
        public DefinitionItem Definition => Definitions?.FirstOrDefault(d => d.HasBody) ?? Definitions?.FirstOrDefault();
        /// <summary>Set when several different symbols share the name: whose references these are, and the 'file:line' of another one when the line did not pick it.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }
        /// <summary>References of this page with their line text: for code (marker expansion, IPC); the model gets <see cref="ReferenceGroups"/>.</summary>
        [JsonIgnore]
        public List<ReferenceItem> References { get; set; }
        /// <summary>The page's references by file, each line once, without text: copying 98 full entries made the model drop and mangle lines (A1.29).</summary>
        [JsonProperty("references")]
        public List<ReferenceFileGroup> ReferenceGroups => GroupByFile(References);
        [JsonProperty("total_references")]
        public int TotalReferences { get; set; }
        /// <summary>Which page this is: "page 2 of 3". Only data.</summary>
        [JsonProperty("showing", NullValueHandling = NullValueHandling.Ignore)]
        public string Showing { get; set; }
        [JsonProperty("next_page_token", NullValueHandling = NullValueHandling.Ignore)]
        public string NextPageToken { get; set; }
        [JsonProperty("has_more_results")]
        public bool HasMoreResults { get; set; }
        [JsonProperty("warning", NullValueHandling = NullValueHandling.Ignore)]
        public string Warning { get; set; }

        /// <summary>Groups references by file in the order of first appearance; a line used twice is listed once.</summary>
        internal static List<ReferenceFileGroup> GroupByFile(IEnumerable<ReferenceItem> references)
        {
            var groups = new List<ReferenceFileGroup>();
            var byFile = new Dictionary<string, ReferenceFileGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in references ?? Enumerable.Empty<ReferenceItem>())
            {
                if (reference == null || string.IsNullOrEmpty(reference.FilePath))
                    continue;
                if (!byFile.TryGetValue(reference.FilePath, out var group))
                {
                    group = new ReferenceFileGroup { FilePath = reference.FilePath, Lines = new List<int>() };
                    byFile.Add(reference.FilePath, group);
                    groups.Add(group);
                }
                if (!group.Lines.Contains(reference.LineNumber))
                    group.Lines.Add(reference.LineNumber);
            }
            return groups;
        }
    }

    /// <summary>One name of a 'symbol_names' call: its definitions only.</summary>
    internal class SymbolDefinitionsBlock
    {
        [JsonProperty("symbol_name")]
        public string SymbolName { get; set; }
        [JsonProperty("success")]
        public bool Success { get; set; }
        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }
        /// <summary>How a qualified name was read, or the place file_path limited the definitions to.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }
        [JsonProperty("definitions")]
        public List<DefinitionItem> Definitions { get; set; }
    }

    /// <summary>Response of a call with 'symbol_names': one block per name in request order.</summary>
    internal class SymbolInfoMultiResponse
    {
        [JsonProperty("symbols")]
        public List<SymbolDefinitionsBlock> Symbols { get; set; }
        [JsonProperty("success")]
        public bool Success { get; set; }
        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }
        [JsonProperty("warning", NullValueHandling = NullValueHandling.Ignore)]
        public string Warning { get; set; }
    }
}
