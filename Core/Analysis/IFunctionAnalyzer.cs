using System.Collections.Generic;
using System.Threading;

namespace RevZ.Core.Analysis;

// Analyzers inspect the IR without modifying it.
public interface IFunctionAnalyzer
{
    IEnumerable<AnalysisFinding> Analyze(AnalysisContext context, CancellationToken cancellationToken = default);
}
