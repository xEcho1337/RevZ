using System.Diagnostics.CodeAnalysis;

namespace Tools
{
    public interface ITool
    {
        byte MinArgumentsNeeded();

        [DoesNotReturn]
        void Usage(string tool_name);
        void Run(string[] args);
    }
}
