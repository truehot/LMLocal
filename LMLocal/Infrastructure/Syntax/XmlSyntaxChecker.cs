using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>Checks that an XML document is well formed without resolving external resources.</summary>
    internal sealed class XmlSyntaxChecker : ISyntaxChecker
    {
        public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
        {
            errors = new List<SyntaxError>();
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = null,
                MaxCharactersFromEntities = 1000000,
                ConformanceLevel = ConformanceLevel.Document
            };

            try
            {
                using (var input = new StringReader(sourceCode ?? string.Empty))
                using (var reader = XmlReader.Create(input, settings))
                {
                    while (reader.Read()) { }
                }

                return true;
            }
            catch (XmlException ex)
            {
                errors.Add(new SyntaxError
                {
                    Id = "XML-SYNTAX",
                    StartLine = ex.LineNumber,
                    StartColumn = ex.LinePosition,
                    EndLine = ex.LineNumber,
                    EndColumn = ex.LinePosition,
                    Message = ex.Message
                });
                return false;
            }
        }
    }
}
