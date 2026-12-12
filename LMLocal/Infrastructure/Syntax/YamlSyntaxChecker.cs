using System.Collections.Generic;
using System.IO;
using YamlDotNet.Core;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>Checks YAML with the YamlDotNet parser only: several documents, custom tags and an empty file are valid.</summary>
    internal sealed class YamlSyntaxChecker : ISyntaxChecker
    {
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();
            try
            {
                var parser = new Parser(new StringReader(sourceCode ?? string.Empty));
                while (parser.MoveNext()) { }
                return true;
            }
            catch (YamlException ex)
            {
                errors.Add(new SyntaxError
                {
                    Id = "YAML-SYNTAX",
                    StartLine = (int)ex.Start.Line,
                    StartColumn = (int)ex.Start.Column,
                    EndLine = (int)ex.End.Line,
                    EndColumn = (int)ex.End.Column,
                    Message = FirstLine(ex.Message)
                });
                return false;
            }
        }

        private static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message))
                return "Invalid YAML.";

            int end = message.IndexOfAny(new[] { '\r', '\n' });
            return (end < 0 ? message : message.Substring(0, end)).Trim();
        }
    }
}
