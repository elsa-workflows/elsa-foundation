using System.Text;
using System.Xml;

namespace Elsa.Decisions.Core;

/// <summary>The standalone compiler and evaluator for the bounded Elsa DMN table profile.</summary>
public sealed class DecisionEngine : IDecisionCompiler, IDecisionEvaluator
{
    public DecisionCompilation Compile(string xml, CancellationToken cancellationToken = default)
    {
        var parser = new DecisionXml(cancellationToken);
        try
        {
            var table = parser.Parse(xml);
            if (table is null)
                return new(null, parser.Diagnostics);

            var canonical = DecisionXml.Canonical(table, cancellationToken);
            if (canonical.Length > DecisionXml.MaximumXmlBytes)
                return CompilationFailure("CanonicalDocumentTooLarge");

            var artifact = new DecisionArtifact(
                table.Id,
                DecisionXml.Hash(DecisionXml.Bytes(xml)),
                DecisionXml.Hash(canonical),
                DecisionXml.Profile,
                DecisionXml.Semantics,
                canonical);

            return new(artifact, []);
        }
        catch (OperationCanceledException)
        {
            return CompilationFailure("Cancelled");
        }
        catch (XmlException)
        {
            return CompilationFailure("InvalidXml");
        }
        catch (EncoderFallbackException)
        {
            return CompilationFailure("InvalidUnicode");
        }
        catch (DecisionLanguageException exception)
        {
            return CompilationFailure(exception.Code);
        }
    }

    public DecisionEvaluation Evaluate(
        DecisionArtifact artifact,
        IReadOnlyDictionary<string, DecisionValue> inputs,
        int operationBudget = DecisionXml.MaximumOperations,
        CancellationToken cancellationToken = default) =>
        new DecisionEvaluationRun(artifact, operationBudget, cancellationToken).Evaluate(inputs);

    private static DecisionCompilation CompilationFailure(string code) =>
        new(null, [new DecisionDiagnostic(code, "Decision content could not be compiled under the supported profile.")]);
}
