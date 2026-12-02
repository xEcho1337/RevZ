using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;

namespace RevZ.Core.Analysis;

public static class AnalysisRunner
{
    public static ImmutableArray<AnalysisFinding> Run(
        AnalysisContext context,
        IEnumerable<IFunctionAnalyzer> analyzers,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var findings = ImmutableArray.CreateBuilder<AnalysisFinding>();

        foreach (var analyzer in analyzers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var finding in analyzer.Analyze(context, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                findings.Add(finding);
            }
        }

        return findings.ToImmutable();
    }
}
