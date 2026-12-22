using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>Validates TypeScript syntax with Visual Studio's own <c>tsserver.js</c> run by Node; a missing tool or a failed run accepts the source, because the check must not block file edits.</summary>
    internal sealed class TypeScriptSyntaxChecker : ISyntaxChecker
    {
        private const string ErrorId = "TS-SYNTAX";

        /// <summary>A syntax check runs on every edit, so it must fail fast instead of delaying the file tool.</summary>
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(2);

        /// <summary>Removed for the check run only: an inherited <c>NODE_OPTIONS</c> with an unsuitable <c>--require</c> makes Node exit before the script starts.</summary>
        private static readonly IReadOnlyList<string> RemovedVariables = new[] { "NODE_OPTIONS" };

        /// <summary>The check itself; loading <c>tsserver.js</c> captures <c>console.log</c> and starts reading stdin, so stdin is read first, output goes through <c>writeSync</c> and the process exits explicitly. Import attributes, <c>import defer</c> and quoted import or export names, unknown to the parser of Visual Studio, are rewritten to the forms it knows, and errors are mapped back to the source.</summary>
        private const string CheckScript = @"
const fs = require('fs');
const source = fs.readFileSync(0, 'utf8');
let code = 0;
try {
  const ts = require(process.argv[1]);
  const kinds = ts.SyntaxKind;
  const parse = text => ts.createSourceFile(process.argv[2], text, ts.ScriptTarget.Latest, false);
  const original = parse(source);
  let file = original;
  let edits = [];
  const nameErrors = [];

  const toSource = position => {
    let shift = 0;
    for (const edit of edits) {
      const start = edit.pos + shift;
      if (position <= start) break;
      if (position < start + edit.text.length) return edit.pos;
      shift += edit.text.length - (edit.end - edit.pos);
    }
    return position - shift;
  };

  const findNewSyntax = () => {
    const found = [];
    const token = /[A-Za-z_$][\w$]*|'(?:[^'\\\r\n]|\\.)*'|\x22(?:[^\x22\\\r\n]|\\.)*\x22|[\s\S]/y;
    const next = from => {
      const pos = ts.skipTrivia(file.text, from);
      token.lastIndex = pos;
      const match = token.exec(file.text);
      const text = match ? match[0] : '';
      return { pos, end: pos + text.length, text };
    };
    const isString = t => t.text.length > 1 && (t.text[0] === '\'' || t.text[0] === '\x22');
    const replaceName = t => {
      const pos = toSource(t.pos);
      for (const d of parse(t.text).parseDiagnostics) nameErrors.push({ pos: pos + d.start, end: pos + d.start + d.length, code: d.code, message: d.messageText });
      found.push({ pos: t.pos, end: t.end, text: '_'.repeat(t.text.length) });
    };
    const findStringNames = node => {
      const isImport = node.kind === kinds.ImportDeclaration;
      let current = next(node.getStart(file));
      while (current.text && !isString(current) && current.text !== '{' && current.text !== ';' && current.text !== '*') current = next(current.end);
      if (current.text === '*') {
        const as = next(current.end);
        const name = next(as.end);
        if (!isImport && as.text === 'as' && isString(name)) replaceName(name);
        return;
      }
      if (current.text !== '{') return;
      const sourceNames = [];
      let previous = current;
      for (current = next(current.end); current.text && current.text !== '}' && current.text !== ';'; current = next(current.end)) {
        if (isString(current) && (!isImport || next(current.end).text === 'as')) {
          replaceName(current);
          if (previous.text !== 'as') sourceNames.push(current);
        }
        previous = current;
      }
      if (isImport || current.text !== '}' || next(current.end).text === 'from') return;
      for (const name of sourceNames) nameErrors.push({ pos: toSource(name.pos), end: toSource(name.end), code: 1003, message: 'Identifier expected.' });
    };
    const visit = node => {
      if (node.kind === kinds.ImportDeclaration || node.kind === kinds.ExportDeclaration) findStringNames(node);
      if ((node.kind === kinds.ImportDeclaration || node.kind === kinds.ExportDeclaration) && node.moduleSpecifier && !node.assertClause && !node.attributes) {
        const keyword = next(node.moduleSpecifier.end);
        if (keyword.text === 'with' && next(keyword.end).text === '{')
          found.push({ pos: node.moduleSpecifier.end, end: keyword.end, text: ' assert' });
      } else if (node.kind === kinds.ImportEqualsDeclaration && node.name.text === 'defer' && next(node.name.end).text === '*') {
        found.push({ pos: node.name.getStart(file), end: node.name.end, text: '     ' });
      } else if (node.kind === kinds.ImportType) {
        const comma = next(node.argument.end);
        const brace = next(comma.end);
        const keyword = next(brace.end);
        if (comma.text === ',' && brace.text === '{' && keyword.text === 'with') {
          found.push({ pos: keyword.pos, end: keyword.end, text: 'assert' });
        } else if (node.assertions) {
          const trailing = next(node.assertions.assertClause.end);
          if (trailing.text === ',' && next(trailing.end).text === '}')
            found.push({ pos: trailing.pos, end: trailing.end, text: ' ' });
        }
      }
    };
    const pending = [file];
    while (pending.length) {
      const node = pending.pop();
      visit(node);
      ts.forEachChild(node, child => { pending.push(child); });
    }
    return found.map(edit => ({ pos: toSource(edit.pos), end: toSource(edit.end), text: edit.text }));
  };

  for (let pass = 0; pass < 20 && file.parseDiagnostics.length; pass++) {
    const found = findNewSyntax();
    if (!found.length) break;
    edits = edits.concat(found).sort((a, b) => a.pos - b.pos);
    let text = '';
    let last = 0;
    for (const edit of edits) {
      text += source.slice(last, edit.pos) + edit.text;
      last = edit.end;
    }
    file = parse(text + source.slice(last));
  }

  const parserErrors = file.parseDiagnostics.map(d => ({ pos: toSource(d.start), end: toSource(d.start + d.length), code: d.code, message: d.messageText }));
  const errors = nameErrors.concat(parserErrors).sort((a, b) => a.pos - b.pos).slice(0, 10).map(error => {
    const start = original.getLineAndCharacterOfPosition(error.pos);
    const end = original.getLineAndCharacterOfPosition(error.end);
    return { id: 'TS' + error.code, line: start.line + 1, column: start.character + 1, end_line: end.line + 1, end_column: end.character + 1, message: ts.flattenDiagnosticMessageText(error.message, ' ') };
  });
  if (errors.length) { fs.writeSync(1, JSON.stringify(errors)); code = 1; }
} catch (e) { fs.writeSync(2, String(e && e.message || e)); code = 2; }
process.exit(code);
";

        private static int _missingToolsWarned;

        private readonly bool _isTsx;
        private readonly ITypeScriptToolLocator _locator;
        private readonly IToolProcessRunner _runner;

        /// <summary>Both dependencies are optional so the factory can create the checker without DI; the shared locator searches once per VS session.</summary>
        internal TypeScriptSyntaxChecker(bool isTsx, ITypeScriptToolLocator locator = null, IToolProcessRunner runner = null)
        {
            _isTsx = isTsx;
            _locator = locator ?? TypeScriptToolLocator.Shared;
            _runner = runner ?? new ToolProcessRunner();
        }

        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();

            if (string.IsNullOrEmpty(sourceCode))
                return true;

            if (!_locator.TryLocate(out string nodePath, out string tsServerPath))
            {
                if (Interlocked.Exchange(ref _missingToolsWarned, 1) == 0)
                    InternalLogger.Warn("TypeScriptSyntaxChecker: node.exe or tsserver.js of Visual Studio was not found. TypeScript syntax is not checked; the JavaScript and TypeScript language support component provides them.");

                return true;
            }

            ToolProcessResult result;
            try
            {
                result = _runner.RunExecutableSync(
                    nodePath, BuildArguments(tsServerPath), Path.GetTempPath(), CheckTimeout, StripBom(sourceCode), RemovedVariables);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("TypeScriptSyntaxChecker: the syntax check could not run; the source is accepted", ex);
                return true;
            }

            if (result == null || result.Cancelled || result.TimedOut)
            {
                InternalLogger.Warn("TypeScriptSyntaxChecker: the syntax check timed out or was cancelled; the source is accepted");
                return true;
            }

            if (result.ExitCode == 0)
                return true;

            if (result.ExitCode != 1)
            {
                InternalLogger.Warn($"TypeScriptSyntaxChecker: the check failed with exit code {result.ExitCode}; the source is accepted. {result.StdErr}");
                return true;
            }

            List<SyntaxError> parsed = ParseErrors(result.StdOut);
            if (parsed == null || parsed.Count == 0)
            {
                InternalLogger.Warn("TypeScriptSyntaxChecker: unexpected result (exit code 1); the source is accepted");
                return true;
            }

            errors.AddRange(parsed);
            return false;
        }

        private IReadOnlyList<string> BuildArguments(string tsServerPath)
        {
            return new[] { "-e", CheckScript, tsServerPath, _isTsx ? "file.tsx" : "file.ts" };
        }

        /// <summary>Errors the check script printed as JSON, or null when stdout does not have that structure.</summary>
        internal static List<SyntaxError> ParseErrors(string standardOutput)
        {
            if (string.IsNullOrWhiteSpace(standardOutput))
                return null;

            try
            {
                var errors = new List<SyntaxError>();
                foreach (JToken token in JArray.Parse(standardOutput))
                {
                    if (!(token is JObject item) || item["message"]?.Type != JTokenType.String)
                        continue;

                    int startLine = ReadInt(item, "line", 1);
                    int startColumn = ReadInt(item, "column", 1);
                    string message = item.Value<string>("message");

                    errors.Add(new SyntaxError
                    {
                        Id = item.Value<string>("id") ?? ErrorId,
                        StartLine = startLine,
                        StartColumn = startColumn,
                        EndLine = ReadInt(item, "end_line", startLine),
                        EndColumn = ReadInt(item, "end_column", startColumn + 1),
                        Message = $"Line {startLine}, col {startColumn}: {message}",
                        Severity = "Error"
                    });
                }

                return errors;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string StripBom(string sourceCode)
        {
            if (sourceCode[0] != '\uFEFF')
                return sourceCode;

            return sourceCode.Substring(1);
        }

        private static int ReadInt(JObject payload, string name, int fallback)
        {
            JToken token = payload[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;

            return token.Type == JTokenType.Integer && TryRead(token, out int value) && value > 0 ? value : fallback;
        }

        private static bool TryRead(JToken token, out int value)
        {
            try
            {
                value = token.Value<int>();
                return true;
            }
            catch (Exception)
            {
                value = 0;
                return false;
            }
        }
    }
}
