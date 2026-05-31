using System.Linq;
using Revbro.Core.IR;

namespace Revbro.Core.Decompilation;

public static class PhiElimination
{
    public static void Run(Module mod)
    {
        foreach (var func in mod.Functions)
        {
            // If we loop normally and, at the end, remove Phi nodes then if a next Phi requires
            // a `Value`s that was reassigned we perform more work.
            // So loop in reverse order, since we reassigned immediatly all `Value`s referenced
            // by a Phi node.
            for (int i = func.Values.Count - 1; i >= 0; i--)
            {
                if (func.Values[i] is not Phi)
                    continue;

                var phi = (Phi)func.Values[i];
                foreach (var v in phi.Inputs)
                {
                    v.Name = phi.Name;
                    v.Version = phi.Version;
                }

                func.Values[i] = new Value(phi.Name, phi.Version, phi.Type);
                //func.Values.RemoveAt(i);
            }
        }
    }
}
