using System.Diagnostics.CodeAnalysis;

namespace Tools
{
    public interface ITool
    {
        byte MinArgumentsNeeded();

        [DoesNotReturn]
        void Usage(string toolName);
        void Run(string[] args);
    }
}
