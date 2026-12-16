using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Build metadata of one <c>.vcxproj</c> configuration, read from the project XML.</summary>
    internal sealed class VcxprojMetadata
    {
        public VcxprojMetadata(
            string configuration,
            string platform,
            string projectName,
            string configurationType,
            string outDir,
            string targetName,
            string targetExt,
            bool usesNativeUnitTest,
            IReadOnlyList<string> testFrameworkHints)
        {
            Configuration = configuration;
            Platform = platform;
            ProjectName = projectName;
            ConfigurationType = configurationType;
            OutDir = outDir;
            TargetName = targetName;
            TargetExt = targetExt;
            UsesNativeUnitTest = usesNativeUnitTest;
            TestFrameworkHints = testFrameworkHints ?? new string[0];
        }

        /// <summary>Project configuration the values belong to (<c>Debug</c>); null when it could not be read.</summary>
        public string Configuration { get; }

        /// <summary>Project platform as the <c>.vcxproj</c> names it (<c>x64</c>, <c>Win32</c>).</summary>
        public string Platform { get; }

        /// <summary>Name of the project file without its extension; the default <c>TargetName</c>.</summary>
        public string ProjectName { get; }

        /// <summary><c>Application</c>, <c>DynamicLibrary</c>, <c>StaticLibrary</c> and the other MSBuild configuration types.</summary>
        public string ConfigurationType { get; }

        /// <summary>Output directory of the configuration with the MSBuild macros expanded; null when absent or still unresolved.</summary>
        public string OutDir { get; }

        public string TargetName { get; }

        /// <summary>Extension of the produced binary (<c>.exe</c>, <c>.dll</c>), taken from <c>TargetExt</c> or the configuration type.</summary>
        public string TargetExt { get; }

        /// <summary>True for a Native Unit Test project (<c>ProjectSubType</c> <c>NativeUnitTestProject</c> or <c>UseNativeUnitTest</c>).</summary>
        public bool UsesNativeUnitTest { get; }

        /// <summary>Lowercased package ids and reference paths of the project and of its <c>packages.config</c>.</summary>
        public IReadOnlyList<string> TestFrameworkHints { get; }

        public string OutputFileName => TargetName + TargetExt;

        public bool ProducesExecutable => string.Equals(TargetExt, ".exe", StringComparison.OrdinalIgnoreCase);

        public bool ProducesDynamicLibrary => string.Equals(TargetExt, ".dll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads <see cref="VcxprojMetadata"/> with DTD processing prohibited.</summary>
    internal static class VcxprojMetadataReader
    {
        private const long MaxDocumentChars = 20L * 1024 * 1024;

        private const string ConfigurationTypeProperty = "ConfigurationType";
        private const string OutDirProperty = "OutDir";
        private const string TargetNameProperty = "TargetName";
        private const string TargetExtProperty = "TargetExt";
        private const string UseNativeUnitTestProperty = "UseNativeUnitTest";
        private const string ProjectSubTypeProperty = "ProjectSubType";
        private const string NativeUnitTestProjectSubType = "NativeUnitTestProject";

        private static readonly string[] TrackedProperties =
        {
            ConfigurationTypeProperty, OutDirProperty, TargetNameProperty, TargetExtProperty, UseNativeUnitTestProperty, ProjectSubTypeProperty
        };

        /// <summary>Metadata of the configuration and platform; unreadable values fall back to the MSBuild defaults.</summary>
        public static VcxprojMetadata Read(string vcxprojPath, string solutionDirectory, string configuration, string platform)
        {
            if (string.IsNullOrEmpty(vcxprojPath))
                throw new ArgumentException("The project path is empty.", nameof(vcxprojPath));

            string fullPath = vcxprojPath;
            try { fullPath = Path.GetFullPath(vcxprojPath); }
            catch (Exception) { }

            string projectDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;
            string projectName = Path.GetFileNameWithoutExtension(fullPath);

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var hints = new List<string>();

            try
            {
                XDocument document = LoadSecure(fullPath);
                ApplyPropertyGroups(document, configuration, platform, values);
                CollectReferenceHints(document, hints, configuration, platform);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"VcxprojMetadataReader: cannot read '{vcxprojPath}'", ex);
            }

            CollectPackagesConfigHints(projectDirectory, hints);

            string configurationType = GetValue(values, ConfigurationTypeProperty);
            string targetExt = NormalizeExtension(GetValue(values, TargetExtProperty), configurationType);
            string targetName = ExpandMacros(GetValue(values, TargetNameProperty), solutionDirectory, projectDirectory, configuration, platform, projectName);
            if (string.IsNullOrWhiteSpace(targetName))
                targetName = projectName;

            string outDir = ExpandMacros(GetValue(values, OutDirProperty), solutionDirectory, projectDirectory, configuration, platform, projectName);
            if (!string.IsNullOrWhiteSpace(outDir))
                outDir = EnsureTrailingSeparator(ResolveRelativeDirectory(outDir.Trim(), projectDirectory));

            return new VcxprojMetadata(
                configuration,
                platform,
                projectName,
                configurationType,
                string.IsNullOrWhiteSpace(outDir) || outDir.IndexOf("$(", StringComparison.Ordinal) >= 0 ? null : outDir,
                targetName.Trim(),
                targetExt,
                string.Equals(GetValue(values, UseNativeUnitTestProperty), "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(GetValue(values, ProjectSubTypeProperty), NativeUnitTestProjectSubType, StringComparison.OrdinalIgnoreCase),
                DistinctHints(hints));
        }

        /// <summary>Paths the built binary of this platform may be at: the resolved <c>OutDir</c>, or else the MSBuild default under the solution and the project.</summary>
        public static List<string> ResolveBinaryCandidates(VcxprojMetadata metadata, string vcxprojPath, string solutionDirectory)
        {
            var candidates = new List<string>();
            if (metadata == null)
                return candidates;

            string fileName = metadata.OutputFileName;
            if (!string.IsNullOrEmpty(metadata.OutDir))
            {
                AddCandidate(candidates, Combine(metadata.OutDir, fileName));
                return candidates;
            }

            string platformFolder = string.IsNullOrEmpty(metadata.Platform) || IsName(metadata.Platform, "Win32") ? null : metadata.Platform;

            string solutionRoot = EnsureTrailingSeparator(solutionDirectory);
            if (!string.IsNullOrEmpty(solutionRoot))
                AddCandidate(candidates, Combine(solutionRoot, platformFolder, metadata.Configuration, fileName));

            string projectRoot = EnsureTrailingSeparator(TryGetDirectoryName(vcxprojPath));
            if (!string.IsNullOrEmpty(projectRoot))
                AddCandidate(candidates, Combine(projectRoot, platformFolder, metadata.Configuration, fileName));

            return candidates;
        }

        /// <summary>Default extension of an MSBuild configuration type.</summary>
        internal static string DefaultExtension(string configurationType)
        {
            switch ((configurationType ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "application": return ".exe";
                case "dynamiclibrary": return ".dll";
                case "staticlibrary": return ".lib";
                default: return ".exe";
            }
        }

        /// <summary>A relative <c>OutDir</c> is relative to the project directory.</summary>
        private static string ResolveRelativeDirectory(string directory, string projectDirectory)
        {
            try
            {
                if (Path.IsPathRooted(directory) || string.IsNullOrEmpty(projectDirectory))
                    return directory;

                return Path.Combine(projectDirectory, directory);
            }
            catch (Exception)
            {
                return directory;
            }
        }

        /// <summary>Expands the known MSBuild macros; an unknown one is left as is, so the value stays unresolved.</summary>
        internal static string ExpandMacros(
            string value, string solutionDirectory, string projectDirectory, string configuration, string platform, string projectName)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            var result = new StringBuilder(value.Length + 32);
            int index = 0;
            while (index < value.Length)
            {
                int start = value.IndexOf("$(", index, StringComparison.Ordinal);
                if (start < 0)
                {
                    result.Append(value, index, value.Length - index);
                    break;
                }

                int end = value.IndexOf(')', start + 2);
                if (end < 0)
                {
                    result.Append(value, index, value.Length - index);
                    break;
                }

                result.Append(value, index, start - index);
                string macroName = value.Substring(start + 2, end - start - 2).Trim();
                string replacement = ResolveMacro(macroName, solutionDirectory, projectDirectory, configuration, platform, projectName);
                result.Append(replacement ?? value.Substring(start, end - start + 1));
                index = end + 1;
            }

            return result.ToString();
        }

        /// <summary>True when a condition holds for the configuration; an undecidable one does not.</summary>
        internal static bool IsConditionSatisfied(string condition, string configuration, string platform)
        {
            return EvaluateCondition(condition, configuration, platform) == ConditionState.Satisfied;
        }

        /// <summary>Outcome of an MSBuild condition.</summary>
        private enum ConditionState
        {
            Satisfied,
            Unsatisfied,
            Undecidable
        }

        private static ConditionState EvaluateCondition(string condition, string configuration, string platform)
        {
            if (string.IsNullOrWhiteSpace(condition))
                return ConditionState.Satisfied;

            string expanded = ExpandCondition(condition, configuration, platform);
            if (expanded.IndexOf("$(", StringComparison.Ordinal) >= 0)
                return ConditionState.Undecidable;

            foreach (string part in SplitOnAnd(expanded))
            {
                bool? comparison = EvaluateComparison(part);
                if (comparison == null)
                    return ConditionState.Undecidable;

                if (comparison.Value == false)
                    return ConditionState.Unsatisfied;
            }

            return ConditionState.Satisfied;
        }

        private static string ExpandCondition(string condition, string configuration, string platform)
        {
            string expanded = condition;
            expanded = ReplaceMacro(expanded, "Configuration", configuration);
            expanded = ReplaceMacro(expanded, "PlatformTarget", PlatformTarget(platform));
            expanded = ReplaceMacro(expanded, "Platform", platform);
            return expanded;
        }

        private static string ReplaceMacro(string value, string macroName, string replacement)
        {
            if (replacement == null)
                return value;

            return ReplaceOrdinalIgnoreCase(value, "$(" + macroName + ")", replacement);
        }

        private static string ReplaceOrdinalIgnoreCase(string value, string search, string replacement)
        {
            int index = value.IndexOf(search, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return value;

            var result = new StringBuilder(value.Length);
            int position = 0;
            while (index >= 0)
            {
                result.Append(value, position, index - position);
                result.Append(replacement);
                position = index + search.Length;
                index = value.IndexOf(search, position, StringComparison.OrdinalIgnoreCase);
            }

            result.Append(value, position, value.Length - position);
            return result.ToString();
        }

        /// <summary>Splits on the MSBuild <c>And</c> operator; <c>Or</c> stays undecidable.</summary>
        private static IEnumerable<string> SplitOnAnd(string condition)
        {
            return Regex.Split(condition, @"\s+and\s+", RegexOptions.IgnoreCase);
        }

        /// <summary>One <c>'left'=='right'</c> comparison, or null when the text is not such a comparison.</summary>
        private static bool? EvaluateComparison(string expression)
        {
            string text = expression.Trim();
            if (text.Length == 0)
                return null;

            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                return false;

            int equals = text.IndexOf("==", StringComparison.Ordinal);
            int notEquals = text.IndexOf("!=", StringComparison.Ordinal);
            if (equals < 0 && notEquals < 0)
                return null;

            bool negate = notEquals >= 0 && (equals < 0 || notEquals < equals);
            int operatorIndex = negate ? notEquals : equals;

            string left = Unquote(text.Substring(0, operatorIndex));
            string right = Unquote(text.Substring(operatorIndex + 2));
            if (left == null || right == null)
                return null;

            bool equal = AreEqual(left, right);
            return negate ? !equal : equal;
        }

        /// <summary>Compares condition values; <c>Win32</c> and <c>x86</c> match, also inside a <c>Configuration|Platform</c> pair.</summary>
        private static bool AreEqual(string left, string right)
        {
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase) || IsWin32AliasOfX86(left, right))
                return true;

            int leftBar = left.IndexOf('|');
            int rightBar = right.IndexOf('|');
            if (leftBar < 0 || rightBar < 0)
                return false;

            if (!string.Equals(left.Substring(0, leftBar), right.Substring(0, rightBar), StringComparison.OrdinalIgnoreCase))
                return false;

            string leftPlatform = left.Substring(leftBar + 1);
            string rightPlatform = right.Substring(rightBar + 1);
            return string.Equals(leftPlatform, rightPlatform, StringComparison.OrdinalIgnoreCase) || IsWin32AliasOfX86(leftPlatform, rightPlatform);
        }

        private static bool IsWin32AliasOfX86(string left, string right)
        {
            return (IsName(left, "Win32") && IsName(right, "x86")) || (IsName(left, "x86") && IsName(right, "Win32"));
        }

        private static bool IsName(string value, string expected)
        {
            return string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string Unquote(string operand)
        {
            string text = operand.Trim();
            if (text.Length >= 2)
            {
                char first = text[0];
                char last = text[text.Length - 1];
                if ((first == '\'' && last == '\'') || (first == '"' && last == '"'))
                    return text.Substring(1, text.Length - 2);
            }

            if (text.Length == 0 || text.IndexOf(' ') >= 0 || text.IndexOf('\t') >= 0)
                return null;

            return text;
        }

        private static void ApplyPropertyGroups(XDocument document, string configuration, string platform, Dictionary<string, string> values)
        {
            foreach (XElement element in document.Descendants())
            {
                if (!string.Equals(element.Name.LocalName, "PropertyGroup", StringComparison.Ordinal))
                    continue;

                if (!IsConditionSatisfied((string)element.Attribute("Condition"), configuration, platform))
                    continue;

                foreach (XElement property in element.Elements())
                {
                    string name = property.Name.LocalName;
                    if (!IsTrackedProperty(name))
                        continue;

                    if (!IsConditionSatisfied((string)property.Attribute("Condition"), configuration, platform))
                        continue;

                    string value = property.Value?.Trim();
                    if (string.IsNullOrEmpty(value))
                    {
                        values.Remove(name);
                        continue;
                    }

                    values[name] = value;
                }
            }
        }

        private static bool IsTrackedProperty(string name)
        {
            foreach (string tracked in TrackedProperties)
            {
                if (string.Equals(tracked, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>Package ids, imports and references of the active configuration that may name a test framework.</summary>
        private static void CollectReferenceHints(XDocument document, List<string> hints, string configuration, string platform)
        {
            foreach (XElement element in document.Descendants())
            {
                string name = element.Name.LocalName;
                bool isReference = string.Equals(name, "PackageReference", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "ProjectReference", StringComparison.OrdinalIgnoreCase);
                bool isImport = string.Equals(name, "Import", StringComparison.OrdinalIgnoreCase);
                bool isDependencyList = string.Equals(name, "AdditionalDependencies", StringComparison.OrdinalIgnoreCase);

                if ((!isReference && !isImport && !isDependencyList) || !IsInActiveContext(element, configuration, platform))
                    continue;

                if (isDependencyList)
                {
                    foreach (string dependency in element.Value.Split(';'))
                    {
                        if (dependency.IndexOf("%(", StringComparison.Ordinal) < 0)
                            AddHint(hints, dependency);
                    }
                }
                else
                    AddHint(hints, (string)element.Attribute(isImport ? "Project" : "Include"));
            }
        }

        /// <summary>False when the element or a parent has an unsatisfied condition; an undecidable one keeps the hint.</summary>
        private static bool IsInActiveContext(XElement element, string configuration, string platform)
        {
            for (XElement current = element; current != null; current = current.Parent)
            {
                if (EvaluateCondition((string)current.Attribute("Condition"), configuration, platform) == ConditionState.Unsatisfied)
                    return false;
            }

            return true;
        }

        private static void CollectPackagesConfigHints(string projectDirectory, List<string> hints)
        {
            if (string.IsNullOrEmpty(projectDirectory))
                return;

            string path = Path.Combine(projectDirectory, "packages.config");
            if (!File.Exists(path))
                return;

            try
            {
                XDocument document = LoadSecure(path);
                foreach (XElement element in document.Descendants())
                {
                    if (string.Equals(element.Name.LocalName, "package", StringComparison.OrdinalIgnoreCase))
                        AddHint(hints, (string)element.Attribute("id"));
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"VcxprojMetadataReader: cannot read '{path}': {ex.Message}");
            }
        }

        private static void AddHint(List<string> hints, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            hints.Add(value.Trim().ToLowerInvariant());
        }

        private static IReadOnlyList<string> DistinctHints(List<string> hints)
        {
            var distinct = new List<string>(hints.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string hint in hints)
            {
                if (seen.Add(hint))
                    distinct.Add(hint);
            }

            return distinct;
        }

        private static XDocument LoadSecure(string path)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxDocumentChars
            };

            using (var reader = XmlReader.Create(path, settings))
                return XDocument.Load(reader);
        }

        private static string GetValue(Dictionary<string, string> values, string name)
        {
            string value;
            return values.TryGetValue(name, out value) ? value : null;
        }

        private static string NormalizeExtension(string targetExt, string configurationType)
        {
            if (string.IsNullOrWhiteSpace(targetExt))
                return DefaultExtension(configurationType);

            string extension = targetExt.Trim();
            return extension[0] == '.' ? extension : "." + extension;
        }

        private static string ResolveMacro(
            string macroName, string solutionDirectory, string projectDirectory, string configuration, string platform, string projectName)
        {
            if (IsName(macroName, "SolutionDir")) return EnsureTrailingSeparator(solutionDirectory);
            if (IsName(macroName, "ProjectDir")) return EnsureTrailingSeparator(projectDirectory);
            if (IsName(macroName, "Configuration")) return configuration;
            if (IsName(macroName, "Platform")) return platform;
            if (IsName(macroName, "PlatformTarget")) return PlatformTarget(platform);
            if (IsName(macroName, "ProjectName") || IsName(macroName, "MSBuildProjectName")) return projectName;
            return null;
        }

        /// <summary><c>PlatformTarget</c> of a platform: <c>Win32</c> builds <c>x86</c>.</summary>
        private static string PlatformTarget(string platform)
        {
            if (string.IsNullOrEmpty(platform))
                return platform;

            return IsName(platform, "Win32") ? "x86" : platform;
        }

        /// <summary>Directory with a trailing separator, as the MSBuild <c>SolutionDir</c> and <c>ProjectDir</c> macros have.</summary>
        internal static string EnsureTrailingSeparator(string directory)
        {
            if (string.IsNullOrEmpty(directory))
                return directory;

            char last = directory[directory.Length - 1];
            if (last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
                return directory;

            return directory + Path.DirectorySeparatorChar;
        }

        private static void AddCandidate(List<string> candidates, string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            string normalized;
            try { normalized = Path.GetFullPath(path); }
            catch (Exception) { return; }

            foreach (string existing in candidates)
            {
                if (string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            candidates.Add(normalized);
        }

        private static string Combine(params string[] parts)
        {
            var valid = new List<string>(parts.Length);
            foreach (string part in parts)
            {
                if (!string.IsNullOrEmpty(part))
                    valid.Add(part);
            }

            if (valid.Count == 0)
                return null;

            try { return Path.Combine(valid.ToArray()); }
            catch (Exception) { return null; }
        }

        private static string TryGetDirectoryName(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            try { return Path.GetDirectoryName(Path.GetFullPath(path)); }
            catch (Exception) { return null; }
        }
    }
}
