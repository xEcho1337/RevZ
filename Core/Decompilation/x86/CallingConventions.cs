using System.Collections.Immutable;
using Revbro.Core.IR.IRBuilder;

namespace Revbro.Core.Decompilation.x86;

public static class CallingConventions
{
    // TODO: finish implementing (check https://refspecs.linuxbase.org/elf/x86_64-abi-0.99.pdf )
    public static readonly CallingConvention SysV = new(
        "sysv", true,
        [Registers.RDI, Registers.RSI, Registers.RDX, Registers.R8, Registers.R9],
        Registers.RAX
    );

    public static readonly ImmutableArray<CallingConvention> Conventions = [
        SysV,
    ];
}
