using System;
using System.Collections.Generic;
using AngleSharp.Css.Dom.Events;
using AngleSharp.Css.Parser;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using AngleSharp.Text;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Syntax
{
    internal static class AngleSharpDiagnostic
    {
        public static SyntaxError Create(string prefix, int code, TextPosition position, string message)
        {
            return new SyntaxError
            {
                Id = prefix + code,
                StartLine = position.Line,
                StartColumn = position.Column,
                EndLine = position.Line,
                EndColumn = position.Column,
                Message = message
            };
        }
    }

    internal sealed class HtmlSyntaxChecker : ISyntaxChecker
    {
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            var diagnostics = new List<SyntaxError>();
            errors = diagnostics;
            if (string.IsNullOrEmpty(sourceCode)) return true;

            try
            {
                var parser = new HtmlParser();
                parser.Error += (sender, args) =>
                {
                    var error = (HtmlErrorEvent)args;
                    diagnostics.Add(AngleSharpDiagnostic.Create("HTML-", error.Code, error.Position, error.Message));
                };
                parser.ParseDocument(sourceCode);
                return diagnostics.Count == 0;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("AngleSharp could not validate HTML syntax", ex);
                diagnostics.Clear();
                diagnostics.Add(new SyntaxError { Id = "HTML-CHECKER", Message = "HTML syntax check failed: " + ex.Message });
                return false;
            }
        }
    }

    internal sealed class CssSyntaxChecker : ISyntaxChecker
    {
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            var diagnostics = new List<SyntaxError>();
            errors = diagnostics;
            if (string.IsNullOrEmpty(sourceCode)) return true;

            try
            {
                var parser = new CssParser();
                parser.Error += (sender, args) =>
                {
                    var error = (CssErrorEvent)args;
                    diagnostics.Add(AngleSharpDiagnostic.Create("CSS-", error.Code, error.Position, error.Message));
                };
                parser.ParseStyleSheet(sourceCode);
                return diagnostics.Count == 0;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("AngleSharp could not validate CSS syntax", ex);
                diagnostics.Clear();
                diagnostics.Add(new SyntaxError { Id = "CSS-CHECKER", Message = "CSS syntax check failed: " + ex.Message });
                return false;
            }
        }
    }
}

