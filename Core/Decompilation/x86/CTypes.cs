using System.Collections.Immutable;

namespace Revbro.Core.Decompilation.x86;

public static class CTypes
{
    public static readonly ImmutableArray<string?> IntTypes_x64 = [
        null,
        "char",
        "short",
        null,
        "int",
        null,
        null,
        null,
        "long",
    ];

    public static readonly ImmutableArray<string?> IntTypes_x86 = [
        null,
        "char",
        "short",
        null,
        "int",
        null,
        null,
        null,
        "long long",
    ];
}
