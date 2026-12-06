using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>Checks JSON using the syntax accepted by Newtonsoft.Json.</summary>
    internal sealed class JsonSyntaxChecker : ISyntaxChecker
    {
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();
            try
            {
                using (var input = new StringReader(sourceCode ?? string.Empty))
                using (var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None })
                {
                    while (reader.Read() && reader.TokenType == JsonToken.Comment) { }
                    if (reader.TokenType == JsonToken.None || reader.TokenType == JsonToken.Comment)
                    {
                        errors.Add(CreateError(1, 1, "A JSON value is required."));
                        return false;
                    }
                    JToken.ReadFrom(reader);
                    while (reader.Read())
                    {
                        if (reader.TokenType != JsonToken.Comment)
                        {
                            errors.Add(CreateError(reader.LineNumber, reader.LinePosition, "Additional content after the JSON value."));
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (JsonReaderException ex)
            {
                errors.Add(CreateError(ex.LineNumber, ex.LinePosition, ex.Message));
                return false;
            }
        }

        private static SyntaxError CreateError(int line, int column, string message)
        {
            return new SyntaxError
            {
                Id = "JSON-SYNTAX",
                StartLine = line,
                StartColumn = column,
                EndLine = line,
                EndColumn = column,
                Message = message
            };
        }
    }
}
