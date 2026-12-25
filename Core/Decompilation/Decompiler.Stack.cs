using RevZ.Core.Analysis;

namespace RevZ.Core.Decompilation;

public partial class Decompiler
{
    public StackFrameLayout? GetFunctionStackFrame(string name)
    {
        lock (_decompilationGate)
        {
            DecompileFunction(name);

            if (!_irFunctions.TryGetValue(name, out var function))
                return null;

            var layout = function.StackFrame;

            if (layout is null)
                return null;

            return layout with { FunctionName = name };
        }
    }
}
