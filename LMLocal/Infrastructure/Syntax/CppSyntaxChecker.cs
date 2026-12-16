using System;
using System.Collections.Generic;
using System.Text;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>
    /// Checks C and C++ sources structurally without a compiler: literals, comments, bracket balance and preprocessor conditionals; semicolons, templates and types are left to the compiler.
    /// </summary>
    internal sealed class CppSyntaxChecker : ISyntaxChecker
    {
        private const int MaxErrors = 10;
        private const int MaxRawDelimiterLength = 16;
        private const int MaxTrackedDelimiters = 256;
        private const string StringErrorId = "CPP-STRING";
        private const string CharErrorId = "CPP-CHAR";
        private const string CommentErrorId = "CPP-COMMENT";
        private const string PreprocessorErrorId = "CPP-PREPROC";
        private const string SyntaxErrorId = "CPP-SYNTAX";

        /// <summary>
        /// Returns true when the source has no structural errors; a failure of the scanner itself reports the file as valid.
        /// </summary>
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();

            if (string.IsNullOrEmpty(sourceCode))
                return true;

            try
            {
                new Scanner(sourceCode, errors).Run();
                return errors.Count == 0;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("The C/C++ structure check failed, so the file is treated as valid", ex);
                errors.Clear();
                return true;
            }
        }

        /// <summary>An unmatched opening bracket together with its position; conditional ones may stay open inside an asymmetric #if branch.</summary>
        private sealed class DelimiterInfo
        {
            public DelimiterInfo(char character, int line, int column)
            {
                Character = character;
                Line = line;
                Column = column;
            }

            public char Character { get; }

            public int Line { get; }

            public int Column { get; }

            public bool IsConditional { get; set; }
        }

        /// <summary>An open #if/#ifdef/#ifndef frame with the delimiter stack state of its branches.</summary>
        private sealed class ConditionalFrame
        {
            public string Keyword { get; set; }

            public int OpenLine { get; set; }

            public int OpenColumn { get; set; }

            public bool ParentDisabled { get; set; }

            public bool IsDisabled { get; set; }

            public bool SawElse { get; set; }

            public string GuardName { get; set; }

            public bool IsIncludeGuard { get; set; }

            public int LiveBranchCount { get; set; }

            public bool BranchesDiverged { get; set; }

            public List<DelimiterInfo> SavedDelimiters { get; set; }

            public List<DelimiterInfo> FirstBranchDelimiters { get; set; }
        }

        /// <summary>Single linear pass over the source; all state is local to the instance, so one checker serves parallel calls.</summary>
        private sealed class Scanner
        {
            private readonly string _source;
            private readonly List<SyntaxError> _errors;
            private readonly List<DelimiterInfo> _delimiters = new List<DelimiterInfo>();
            private readonly List<ConditionalFrame> _frames = new List<ConditionalFrame>();

            private int _index;
            private int _line = 1;
            private int _column = 1;
            private bool _onlyWhitespaceOnLine = true;
            private bool _delimitersDegraded;
            private bool _fatal;
            private ConditionalFrame _guardCandidate;
            private HashSet<string> _missingRawTerminators;
            private long _rawSearchBudget;

            public Scanner(string source, List<SyntaxError> errors)
            {
                _source = source;
                _errors = errors;

                _rawSearchBudget = 2L * source.Length;

                if (source[0] == '\uFEFF')
                    _index = 1;
            }

            private char Current => _index < _source.Length ? _source[_index] : '\0';

            private bool AtEnd => _index >= _source.Length;

            private bool IsCodeDisabled => _frames.Count > 0 && _frames[_frames.Count - 1].IsDisabled;

            public void Run()
            {
                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                    {
                        Advance();
                        continue;
                    }

                    if (c == ' ' || c == '\t' || c == '\f' || c == '\v')
                    {
                        Advance();
                        continue;
                    }

                    bool disabled = IsCodeDisabled;

                    if (c == '#' && _onlyWhitespaceOnLine)
                    {
                        HandleDirective();
                        continue;
                    }

                    if (c == '/' && Peek(1) == '/')
                    {
                        SkipLineComment();
                        continue;
                    }

                    if (c == '/' && Peek(1) == '*')
                    {
                        SkipBlockComment(!disabled);
                        if (_fatal)
                            return;
                        continue;
                    }

                    _guardCandidate = null;

                    if (disabled)
                    {
                        SkipDisabledToken();
                        continue;
                    }

                    if (IsGarbageCharacter(c))
                    {
                        Report(SyntaxErrorId, _line, _column, $"Unexpected character '{c}' outside string or comment.");
                        Advance();
                        _onlyWhitespaceOnLine = false;
                        continue;
                    }

                    if (IsDigit(c) || (c == '.' && IsDigit(Peek(1))))
                    {
                        SkipNumber();
                        _onlyWhitespaceOnLine = false;
                        continue;
                    }

                    if (c == '"')
                    {
                        ReadStringLiteral(_line, _column);
                        _onlyWhitespaceOnLine = false;
                        continue;
                    }

                    if (c == '\'')
                    {
                        ReadCharLiteral(_line, _column);
                        _onlyWhitespaceOnLine = false;
                        continue;
                    }

                    if (IsIdentifierStart(c))
                    {
                        ReadIdentifierToken();
                        _onlyWhitespaceOnLine = false;
                        continue;
                    }

                    if (c == '{' || c == '}' || c == '(' || c == ')' || c == '[' || c == ']')
                    {
                        HandleDelimiter(c);
                        continue;
                    }

                    Advance();
                    _onlyWhitespaceOnLine = false;
                }

                Finish();
            }

            private void Finish()
            {
                if (_fatal)
                    return;

                if (!_delimitersDegraded)
                {
                    foreach (DelimiterInfo delimiter in _delimiters)
                    {
                        if (delimiter.IsConditional)
                            continue;

                        Report(SyntaxErrorId, delimiter.Line, delimiter.Column, $"Unclosed '{delimiter.Character}'.");
                    }
                }

                foreach (ConditionalFrame frame in _frames)
                    Report(PreprocessorErrorId, frame.OpenLine, frame.OpenColumn, $"Unclosed #{frame.Keyword} directive.");
            }

            private void Advance()
            {
                if (_index >= _source.Length)
                    return;

                char c = _source[_index];

                if (c == '\r')
                {
                    _index++;
                    if (_index < _source.Length && _source[_index] == '\n')
                        _index++;
                    _line++;
                    _column = 1;
                    _onlyWhitespaceOnLine = true;
                    return;
                }

                if (c == '\n')
                {
                    _index++;
                    _line++;
                    _column = 1;
                    _onlyWhitespaceOnLine = true;
                    return;
                }

                _index++;
                _column++;
            }

            private char Peek(int offset)
            {
                int position = _index + offset;
                return position < _source.Length ? _source[position] : '\0';
            }

            private static bool IsNewLine(char c) => c == '\r' || c == '\n';

            private static bool IsDigit(char c) => c >= '0' && c <= '9';

            private static bool IsAsciiLetterOrDigit(char c) =>
                (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || IsDigit(c);

            private static bool IsGarbageCharacter(char c) =>
                c == '`' || c == '\u201C' || c == '\u201D' || c == '\u2018' || c == '\u2019';

            private static bool IsIdentifierStart(char c)
            {
                if (IsGarbageCharacter(c))
                    return false;

                return c == '_' || c == '$' || char.IsLetter(c) || c >= '\u0080';
            }

            private static bool IsIdentifierPart(char c)
            {
                if (IsGarbageCharacter(c))
                    return false;

                return c == '_' || c == '$' || char.IsLetterOrDigit(c) || c >= '\u0080';
            }

            private static bool IsRawStringPrefix(string identifier) =>
                identifier == "R" || identifier == "LR" || identifier == "uR" || identifier == "UR" || identifier == "u8R";

            private static bool IsInvalidRawDelimiterCharacter(char c) =>
                c == ')' || c == '\\' || c == ' ' || c == '\t' || c == '\v' || c == '\f' || IsNewLine(c);

            private static bool IsExponentMarker(char c, bool isHex) =>
                c == 'p' || c == 'P' || (!isHex && (c == 'e' || c == 'E'));

            private static bool IsEncodingPrefix(string identifier) =>
                identifier == "L" || identifier == "u" || identifier == "U" || identifier == "u8";

            private static bool IsZeroExpression(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return false;

                int zeros = 0;
                foreach (char c in text)
                {
                    if (c == ' ' || c == '\t' || c == '\f' || c == '\v' || c == '\r' || c == '\n')
                        continue;

                    if (c == '0')
                    {
                        zeros++;
                        continue;
                    }

                    if (c != '(' && c != ')')
                        return false;
                }

                return zeros == 1;
            }

            private static char ClosingFor(char opening) =>
                opening == '{' ? '}' : opening == '(' ? ')' : ']';

            private void Report(string id, int line, int column, string message)
            {
                if (_errors.Count >= MaxErrors)
                    return;

                _errors.Add(new SyntaxError
                {
                    Id = id,
                    StartLine = line,
                    StartColumn = column,
                    EndLine = line,
                    EndColumn = column + 1,
                    Message = $"Line {line}, col {column}: {message}",
                    Severity = "Error"
                });
            }

            private bool TrySpliceLine()
            {
                int probe = _index + 1;
                while (probe < _source.Length && (_source[probe] == ' ' || _source[probe] == '\t'))
                    probe++;

                if (probe >= _source.Length || !IsNewLine(_source[probe]))
                    return false;

                while (_index <= probe)
                    Advance();

                return true;
            }

            private void SkipLineSplices()
            {
                while (Current == '\\' && TrySpliceLine())
                {
                }
            }

            /// <summary>Skips a backslash inside a literal: a line splice, or an escape whose escaped character may come after further splices.</summary>
            private void SkipBackslashInLiteral()
            {
                if (TrySpliceLine())
                    return;

                Advance();
                SkipLineSplices();
                if (!AtEnd && !IsNewLine(Current))
                    Advance();
            }

            private void SkipLineComment()
            {
                Advance();
                Advance();

                while (!AtEnd && !IsNewLine(Current))
                {
                    if (Current == '\\' && TrySpliceLine())
                        continue;

                    Advance();
                }
            }

            private void SkipBlockComment(bool reportUnclosed = true)
            {
                int line = _line;
                int column = _column;
                Advance();
                Advance();

                while (!AtEnd)
                {
                    if (Current == '*')
                    {
                        Advance();
                        SkipLineSplices();

                        if (Current == '/')
                        {
                            Advance();
                            return;
                        }

                        continue;
                    }

                    Advance();
                }

                if (!reportUnclosed)
                    return;

                Report(CommentErrorId, line, column, "Unclosed comment.");
                _fatal = true;
            }

            private void SkipNumber()
            {
                bool isHex = Current == '0' && (Peek(1) == 'x' || Peek(1) == 'X');

                while (!AtEnd)
                {
                    char c = Current;

                    if (char.IsLetterOrDigit(c) || c == '_' || c == '.')
                    {
                        Advance();
                        continue;
                    }

                    // As in MSVC, a sign after e/E ends a hex literal: 0x1e-'0' is three tokens.
                    if ((c == '+' || c == '-') && _index > 0 && IsExponentMarker(_source[_index - 1], isHex))
                    {
                        Advance();
                        continue;
                    }

                    if (c == '\'' && IsAsciiLetterOrDigit(Peek(1)))
                    {
                        Advance();
                        continue;
                    }

                    return;
                }
            }

            private string ReadIdentifier()
            {
                int start = _index;
                while (!AtEnd && IsIdentifierPart(Current))
                    Advance();

                return _source.Substring(start, _index - start);
            }

            private void ReadIdentifierToken()
            {
                int line = _line;
                int column = _column;
                string identifier = ReadIdentifier();

                if (AtEnd)
                    return;

                // A literal reported after a plain identifier (return"abc) points at its quote, not at the identifier.
                if (!IsRawStringPrefix(identifier) && !IsEncodingPrefix(identifier))
                {
                    line = _line;
                    column = _column;
                }

                if (Current == '"')
                {
                    if (IsRawStringPrefix(identifier))
                        ReadRawString(line, column);
                    else
                        ReadStringLiteral(line, column);
                    return;
                }

                if (Current == '\'')
                    ReadCharLiteral(line, column);
            }

            private void ReadStringLiteral(int openLine, int openColumn)
            {
                Advance();

                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                    {
                        Report(StringErrorId, openLine, openColumn, "Unclosed string literal.");
                        return;
                    }

                    if (c == '\\')
                    {
                        SkipBackslashInLiteral();
                        continue;
                    }

                    if (c == '"')
                    {
                        Advance();
                        return;
                    }

                    Advance();
                }

                Report(StringErrorId, openLine, openColumn, "Unclosed string literal.");
                _fatal = true;
            }

            private void ReadRawString(int openLine, int openColumn)
            {
                Advance();

                int delimiterStart = _index;
                int delimiterLength = 0;

                while (!AtEnd)
                {
                    char c = Current;

                    if (c == '(')
                        break;

                    if (IsInvalidRawDelimiterCharacter(c) || delimiterLength >= MaxRawDelimiterLength)
                    {
                        Report(StringErrorId, openLine, openColumn, "Invalid raw string literal delimiter.");
                        return;
                    }

                    delimiterLength++;
                    Advance();
                }

                if (AtEnd)
                {
                    Report(StringErrorId, openLine, openColumn, "Unclosed raw string literal.");
                    _fatal = true;
                    return;
                }

                string delimiter = _source.Substring(delimiterStart, delimiterLength);
                Advance();

                string terminator = ")" + delimiter + "\"";
                int end = _source.IndexOf(terminator, _index, StringComparison.Ordinal);
                if (end < 0)
                {
                    Report(StringErrorId, openLine, openColumn, "Unclosed raw string literal.");
                    _fatal = true;
                    return;
                }

                while (_index < end + terminator.Length)
                    Advance();
            }

            private void ReadCharLiteral(int openLine, int openColumn)
            {
                Advance();
                SkipLineSplices();

                if (Current == '\'')
                {
                    Advance();
                    Report(CharErrorId, openLine, openColumn, "Empty character literal.");
                    return;
                }

                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                    {
                        Report(CharErrorId, openLine, openColumn, "Unclosed character literal.");
                        return;
                    }

                    if (c == '\\')
                    {
                        SkipBackslashInLiteral();
                        continue;
                    }

                    if (c == '\'')
                    {
                        Advance();
                        return;
                    }

                    Advance();
                }

                Report(CharErrorId, openLine, openColumn, "Unclosed character literal.");
                _fatal = true;
            }

            private void SkipDisabledToken()
            {
                char c = Current;

                if (c == '"' || c == '\'')
                {
                    SkipLiteralLeniently(c);
                    _onlyWhitespaceOnLine = false;
                    return;
                }

                if (IsDigit(c) || (c == '.' && IsDigit(Peek(1))))
                {
                    SkipNumber();
                    _onlyWhitespaceOnLine = false;
                    return;
                }

                if (IsIdentifierStart(c))
                {
                    if (IsRawStringPrefix(ReadIdentifier()) && Current == '"')
                        SkipRawStringLeniently();

                    _onlyWhitespaceOnLine = false;
                    return;
                }

                Advance();
                _onlyWhitespaceOnLine = false;
            }

            /// <summary>Skips a raw string in a disabled branch or a directive tail so that a directive inside it is not taken as real; a malformed one, or one past the search budget, falls back to the ordinary lenient skip.</summary>
            private void SkipRawStringLeniently()
            {
                int delimiterStart = _index + 1;
                int open = delimiterStart;
                while (open < _source.Length && _source[open] != '(' && !IsInvalidRawDelimiterCharacter(_source[open]) &&
                       open - delimiterStart < MaxRawDelimiterLength)
                    open++;

                int end = -1;
                string terminator = null;
                if (open < _source.Length && _source[open] == '(')
                {
                    terminator = ")" + _source.Substring(delimiterStart, open - delimiterStart) + "\"";
                    end = FindRawTerminatorWithinBudget(terminator, open + 1);
                }

                if (end < 0)
                {
                    SkipLiteralLeniently('"');
                    return;
                }

                while (_index < end + terminator.Length)
                    Advance();
            }

            /// <summary>A terminator missing from one position is missing from every later one, and the total searched length stays within twice the source.</summary>
            private int FindRawTerminatorWithinBudget(string terminator, int start)
            {
                if (_rawSearchBudget <= 0 || (_missingRawTerminators != null && _missingRawTerminators.Contains(terminator)))
                    return -1;

                int count = (int)Math.Min(_source.Length - start, _rawSearchBudget);
                int end = _source.IndexOf(terminator, start, count, StringComparison.Ordinal);
                _rawSearchBudget -= end < 0 ? count : end + terminator.Length - start;

                if (end < 0 && count == _source.Length - start)
                {
                    if (_missingRawTerminators == null)
                        _missingRawTerminators = new HashSet<string>(StringComparer.Ordinal);
                    _missingRawTerminators.Add(terminator);
                }

                return end;
            }

            private void SkipLiteralLeniently(char quote)
            {
                Advance();

                while (!AtEnd)
                {
                    char c = Current;

                    if (c == '\\')
                    {
                        SkipBackslashInLiteral();
                        continue;
                    }

                    if (c == quote)
                    {
                        Advance();
                        return;
                    }

                    if (IsNewLine(c))
                        return;

                    Advance();
                }
            }

            private void HandleDelimiter(char c)
            {
                _onlyWhitespaceOnLine = false;

                if (_delimitersDegraded)
                {
                    Advance();
                    return;
                }

                if (c == '{' || c == '(' || c == '[')
                {
                    _delimiters.Add(new DelimiterInfo(c, _line, _column));
                    Advance();
                    return;
                }

                char expected = c == '}' ? '{' : c == ')' ? '(' : '[';

                if (_delimiters.Count == 0)
                {
                    Report(SyntaxErrorId, _line, _column, $"Unexpected '{c}' with no matching '{expected}'.");
                    Advance();
                    return;
                }

                DelimiterInfo top = _delimiters[_delimiters.Count - 1];
                if (top.Character == expected)
                {
                    _delimiters.RemoveAt(_delimiters.Count - 1);
                    Advance();
                    return;
                }

                // Conditional brackets on top may be absent on this path: a match under them makes the state ambiguous, an ordinary bracket under them is the real mismatch.
                int below = _delimiters.Count - 1;
                while (below >= 0 && _delimiters[below].IsConditional && _delimiters[below].Character != expected)
                    below--;

                if (below >= 0 && _delimiters[below].Character == expected)
                {
                    DegradeDelimiters();
                    Advance();
                    return;
                }

                if (below >= 0)
                    top = _delimiters[below];

                Report(SyntaxErrorId, _line, _column,
                    $"Mismatched '{c}', expected '{ClosingFor(top.Character)}' to close '{top.Character}' opened at line {top.Line}, col {top.Column}.");

                int match = -1;
                int lowest = Math.Max(0, _delimiters.Count - 4);
                for (int i = _delimiters.Count - 1; i >= lowest; i--)
                {
                    if (_delimiters[i].Character == expected)
                    {
                        match = i;
                        break;
                    }
                }

                if (match >= 0)
                    _delimiters.RemoveRange(match, _delimiters.Count - match);

                Advance();
            }

            private void DegradeDelimiters()
            {
                _delimitersDegraded = true;
                _delimiters.Clear();
            }

            /// <summary>Stops bracket tracking on a stack too deep for the per-directive snapshots to stay cheap.</summary>
            private void DegradeIfTooDeep()
            {
                if (!_delimitersDegraded && _delimiters.Count > MaxTrackedDelimiters)
                    DegradeDelimiters();
            }

            private void HandleDirective()
            {
                int line = _line;
                int column = _column;
                Advance();
                SkipDirectiveSpacing();
                if (_fatal)
                    return;

                string name = ReadDirectiveName();
                ConditionalFrame guardCandidate = _guardCandidate;
                _guardCandidate = null;

                if (IsCodeDisabled && !IsConditionalDirective(name))
                {
                    SkipLogicalLine();
                    _onlyWhitespaceOnLine = false;
                    return;
                }

                switch (name)
                {
                    case "if":
                        PushFrame(name, line, column, IsZeroExpression(ReadDirectiveRest()));
                        break;

                    case "ifdef":
                        PushFrame(name, line, column, false);
                        SkipLogicalLine();
                        break;

                    case "ifndef":
                        HandleIfndef(line, column);
                        break;

                    case "elif":
                    case "elifdef":
                    case "elifndef":
                        HandleElif(name, line, column);
                        break;

                    case "else":
                        HandleElse(line, column);
                        break;

                    case "endif":
                        HandleEndif(line, column);
                        break;

                    case "include":
                    case "include_next":
                        HandleInclude(line, column);
                        break;

                    case "define":
                        HandleDefine(guardCandidate);
                        break;

                    default:
                        SkipLogicalLine();
                        break;
                }

                _onlyWhitespaceOnLine = false;
            }

            private void SkipDirectiveSpacing()
            {
                while (!AtEnd)
                {
                    char c = Current;

                    if (c == ' ' || c == '\t' || c == '\f' || c == '\v')
                    {
                        Advance();
                        continue;
                    }

                    if (c == '\\' && TrySpliceLine())
                        continue;

                    if (c == '/' && Peek(1) == '*')
                    {
                        SkipBlockComment(!IsCodeDisabled);
                        if (_fatal)
                            return;
                        continue;
                    }

                    return;
                }
            }

            private static bool IsConditionalDirective(string name) =>
                name == "if" || name == "ifdef" || name == "ifndef" || name == "elif" || name == "elifdef" ||
                name == "elifndef" || name == "else" || name == "endif";

            private string ReadDirectiveName()
            {
                int start = _index;
                while (!AtEnd && (char.IsLetterOrDigit(Current) || Current == '_'))
                    Advance();

                return _source.Substring(start, _index - start);
            }

            private void HandleIfndef(int line, int column)
            {
                ConditionalFrame frame = PushFrame("ifndef", line, column, false);
                SkipDirectiveSpacing();
                if (_fatal)
                    return;

                string macro = ReadDirectiveName();
                if (macro.Length > 0 && !frame.IsDisabled)
                {
                    frame.GuardName = macro;
                    _guardCandidate = frame;
                }

                SkipLogicalLine();
            }

            /// <summary>A #define of the name tested by the directly preceding #ifndef makes that #ifndef an include guard.</summary>
            private void HandleDefine(ConditionalFrame guardCandidate)
            {
                SkipDirectiveSpacing();
                if (_fatal)
                    return;

                string macro = ReadDirectiveName();
                if (guardCandidate != null && macro == guardCandidate.GuardName && _frames.Count > 0 &&
                    _frames[_frames.Count - 1] == guardCandidate)
                    guardCandidate.IsIncludeGuard = true;

                ScanDirectiveBody();
            }

            private ConditionalFrame PushFrame(string keyword, int line, int column, bool selfDisabled)
            {
                DegradeIfTooDeep();
                bool parentDisabled = IsCodeDisabled;

                var frame = new ConditionalFrame
                {
                    Keyword = keyword,
                    OpenLine = line,
                    OpenColumn = column,
                    ParentDisabled = parentDisabled,
                    IsDisabled = parentDisabled || selfDisabled,
                    SavedDelimiters = _delimitersDegraded ? null : new List<DelimiterInfo>(_delimiters)
                };

                _frames.Add(frame);
                return frame;
            }

            private void HandleElif(string name, int line, int column)
            {
                if (_frames.Count == 0)
                {
                    Report(PreprocessorErrorId, line, column, $"#{name} without a matching #if.");
                    SkipLogicalLine();
                    return;
                }

                ConditionalFrame frame = _frames[_frames.Count - 1];

                if (frame.SawElse)
                {
                    Report(PreprocessorErrorId, line, column,
                        $"#{name} after #else of the #{frame.Keyword} opened at line {frame.OpenLine}, col {frame.OpenColumn}.");
                }

                bool selfDisabled = name == "elif" && IsZeroExpression(ReadDirectiveRest());
                CompleteBranch(frame, selfDisabled);
                SkipLogicalLine();
            }

            private void HandleElse(int line, int column)
            {
                if (_frames.Count == 0)
                {
                    Report(PreprocessorErrorId, line, column, "#else without a matching #if.");
                    SkipLogicalLine();
                    return;
                }

                ConditionalFrame frame = _frames[_frames.Count - 1];

                if (frame.SawElse)
                {
                    Report(PreprocessorErrorId, line, column,
                        $"Duplicate #else for the #{frame.Keyword} opened at line {frame.OpenLine}, col {frame.OpenColumn}.");
                }

                frame.SawElse = true;
                CompleteBranch(frame, false);
                SkipLogicalLine();
            }

            private void HandleEndif(int line, int column)
            {
                if (_frames.Count == 0)
                {
                    Report(PreprocessorErrorId, line, column, "#endif without a matching #if.");
                    SkipLogicalLine();
                    return;
                }

                ConditionalFrame frame = _frames[_frames.Count - 1];
                _frames.RemoveAt(_frames.Count - 1);

                CloseFrame(frame);
                SkipLogicalLine();
            }

            private void CompleteBranch(ConditionalFrame frame, bool nextSelfDisabled)
            {
                DegradeIfTooDeep();
                RecordBranch(frame);
                frame.IsDisabled = frame.ParentDisabled || nextSelfDisabled;

                if (_delimitersDegraded || frame.SavedDelimiters == null)
                    return;

                _delimiters.Clear();
                _delimiters.AddRange(frame.SavedDelimiters);
            }

            /// <summary>Stores the bracket state of the branch that just ended; a disabled branch tracks no brackets, so it is not compared.</summary>
            private void RecordBranch(ConditionalFrame frame)
            {
                if (frame.IsDisabled || _delimitersDegraded || frame.SavedDelimiters == null)
                    return;

                List<DelimiterInfo> current = new List<DelimiterInfo>(_delimiters);

                if (frame.LiveBranchCount == 0)
                    frame.FirstBranchDelimiters = current;
                else if (!SameShape(frame.FirstBranchDelimiters, current))
                    frame.BranchesDiverged = true;

                frame.LiveBranchCount++;
            }

            private void CloseFrame(ConditionalFrame frame)
            {
                DegradeIfTooDeep();
                RecordBranch(frame);

                if (_delimitersDegraded || frame.SavedDelimiters == null)
                    return;

                if (frame.BranchesDiverged)
                {
                    DegradeDelimiters();
                    return;
                }

                if (frame.LiveBranchCount == 0)
                    return;

                _delimiters.Clear();
                _delimiters.AddRange(frame.FirstBranchDelimiters);

                // With one live branch and no #else the branch may be skipped, so its effect on brackets is conditional; an include guard always runs.
                if (frame.LiveBranchCount == 1 && !frame.SawElse && !frame.IsIncludeGuard)
                    MarkSingleBranchConditional(frame.SavedDelimiters);
            }

            /// <summary>Marks brackets opened by an optional branch as conditional; an ordinary bracket it closed stays open on the other path, so it takes the place of the nearest conditional one or, without one, returns as conditional.</summary>
            private void MarkSingleBranchConditional(List<DelimiterInfo> saved)
            {
                int prefix = 0;
                while (prefix < saved.Count && prefix < _delimiters.Count && ReferenceEquals(saved[prefix], _delimiters[prefix]))
                    prefix++;

                for (int i = prefix; i < _delimiters.Count; i++)
                    _delimiters[i].IsConditional = true;

                int slot = prefix - 1;
                for (int p = saved.Count - 1; p >= prefix; p--)
                {
                    DelimiterInfo closed = saved[p];
                    if (closed.IsConditional)
                        continue;

                    while (slot >= 0 && !_delimiters[slot].IsConditional)
                        slot--;

                    if (slot < 0)
                    {
                        _delimiters.Insert(prefix, new DelimiterInfo(closed.Character, closed.Line, closed.Column) { IsConditional = true });
                        continue;
                    }

                    DelimiterInfo remaining = _delimiters[slot];
                    _delimiters[slot] = remaining.Character == closed.Character
                        ? closed
                        : new DelimiterInfo(remaining.Character, remaining.Line, remaining.Column);
                    slot--;
                }
            }

            private static bool SameShape(List<DelimiterInfo> left, List<DelimiterInfo> right)
            {
                if (left == null || right == null || left.Count != right.Count)
                    return false;

                for (int i = 0; i < left.Count; i++)
                {
                    if (left[i].Character != right[i].Character)
                        return false;
                }

                return true;
            }

            private string ReadDirectiveRest()
            {
                var text = new StringBuilder();

                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                        return text.ToString();

                    if (c == '/' && Peek(1) == '/')
                    {
                        SkipLineComment();
                        return text.ToString();
                    }

                    if (c == '/' && Peek(1) == '*')
                    {
                        SkipBlockComment(!IsCodeDisabled);
                        if (_fatal)
                            return text.ToString();
                        continue;
                    }

                    if (c == '\\' && TrySpliceLine())
                        continue;

                    // A literal is skipped whole; its quote or prefix stays in the text, so the condition is never read as 0.
                    if (c == '"' || c == '\'')
                    {
                        text.Append(c);
                        SkipLiteralLeniently(c);
                        continue;
                    }

                    if (IsDigit(c) || (c == '.' && IsDigit(Peek(1))))
                    {
                        int start = _index;
                        SkipNumber();
                        text.Append(_source, start, _index - start);
                        continue;
                    }

                    if (IsIdentifierStart(c))
                    {
                        string identifier = ReadIdentifier();
                        text.Append(identifier);
                        if (IsRawStringPrefix(identifier) && Current == '"')
                            SkipRawStringLeniently();
                        continue;
                    }

                    text.Append(c);
                    Advance();
                }

                return text.ToString();
            }

            private void SkipLogicalLine()
            {
                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                        return;

                    if (c == '\\' && TrySpliceLine())
                        continue;

                    if (c == '/' && Peek(1) == '/')
                    {
                        SkipLineComment();
                        return;
                    }

                    if (c == '/' && Peek(1) == '*')
                    {
                        SkipBlockComment(!IsCodeDisabled);
                        if (_fatal)
                            return;
                        continue;
                    }

                    if (c == '"' || c == '\'')
                    {
                        SkipLiteralLeniently(c);
                        continue;
                    }

                    if (IsDigit(c) || (c == '.' && IsDigit(Peek(1))))
                    {
                        SkipNumber();
                        continue;
                    }

                    if (IsIdentifierStart(c))
                    {
                        if (IsRawStringPrefix(ReadIdentifier()) && Current == '"')
                            SkipRawStringLeniently();
                        continue;
                    }

                    Advance();
                }
            }

            private void ScanDirectiveBody()
            {
                while (!AtEnd)
                {
                    char c = Current;

                    if (IsNewLine(c))
                        return;

                    if (c == ' ' || c == '\t' || c == '\f' || c == '\v')
                    {
                        Advance();
                        continue;
                    }

                    if (c == '\\' && TrySpliceLine())
                        continue;

                    if (c == '/' && Peek(1) == '/')
                    {
                        SkipLineComment();
                        return;
                    }

                    if (c == '/' && Peek(1) == '*')
                    {
                        SkipBlockComment();
                        if (_fatal)
                            return;
                        continue;
                    }

                    if (IsDigit(c) || (c == '.' && IsDigit(Peek(1))))
                    {
                        SkipNumber();
                        continue;
                    }

                    if (c == '"')
                    {
                        ReadStringLiteral(_line, _column);
                        continue;
                    }

                    if (c == '\'')
                    {
                        ReadCharLiteral(_line, _column);
                        continue;
                    }

                    if (IsIdentifierStart(c))
                    {
                        ReadIdentifierToken();
                        continue;
                    }

                    Advance();
                }
            }

            private void HandleInclude(int line, int column)
            {
                SkipDirectiveSpacing();

                if (_fatal || AtEnd || IsNewLine(Current))
                    return;

                char opener = Current;

                if (opener == '"' || opener == '<')
                {
                    char closer = opener == '"' ? '"' : '>';
                    Advance();

                    while (!AtEnd && Current != closer && !IsNewLine(Current))
                    {
                        if (Current == '\\' && TrySpliceLine())
                            continue;

                        Advance();
                    }

                    if (AtEnd || IsNewLine(Current))
                        Report(PreprocessorErrorId, line, column, "Unclosed #include path.");
                    else
                        Advance();

                    SkipLogicalLine();
                    return;
                }

                SkipLogicalLine();
            }
        }
    }
}
