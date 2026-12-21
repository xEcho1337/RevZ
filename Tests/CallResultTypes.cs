using System.Collections.Frozen;
using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Core.Elf;
using RevZ.Core.IR;
using RevZ.Core.IR.IRBuilder;
using RevZ.Core.IR.IRBuilder.Steps;

namespace RevZ.RegressionTests;

internal static class CallResultTypes
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var mode in new[] { DecompilationMode.All, DecompilationMode.OnDemand })
        {
            test($"A 32-bit call zero test uses its result without an unsigned alias ({mode})", () =>
            {
                // test eax,eax; je zero; mov eax,1; ret; zero: mov eax,0; ret
                var function = Create(mode, "85C07406B801000000C3B800000000C3").DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(!source.Contains("alias") && !source.Contains("uint32_t"), source);
                foreach (var result in new long[] { 0, 1, -1, int.MinValue, uint.MaxValue, 0x100000000 })
                {
                    var execution = new AstExecution(function.Body,
                        callResults: new Dictionary<string, long> { ["main"] = result });
                    assert(execution.ReturnValue == (unchecked((int)result) == 0 ? 0 : 1),
                        $"The eax zero test changed for return value {result}.");
                }
            });

            test($"A call consumed through eax has a 32-bit result ({mode})", () =>
            {
                var decompiler = Create(mode);
                var function = decompiler.DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(source.Contains("int32_t call = main();"), source);
                assert(source.Contains("__syscall(0x3C, call);") && !source.Contains("& 0xFFFFFFFF"), source);

                foreach (var result in new long[] { 0, 42, -1, 0x1234567887654321 })
                {
                    var execution = new AstExecution(function.Body,
                        callResults: new Dictionary<string, long> { ["main"] = result });
                    assert(execution.Syscalls.Single().SequenceEqual(new long[] { 60, unchecked((int)result) }),
                        "Exit must consume the low 32 bits as its integer status.");
                }
            });

            test($"A full rax use keeps the 64-bit call result ({mode})", () =>
            {
                // mov rdx,rax; mov eax,1; syscall; ud2 (write's count is 64-bit)
                var function = Create(mode, "4889C2B8010000000F050F0B").DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(source.Contains("unknown64_t call = main();"), source);
                const long result = 0x1234567887654321;
                var execution = new AstExecution(function.Body,
                    callResults: new Dictionary<string, long> { ["main"] = result });
                assert(execution.Syscalls.Single()[3] == result, "The high return bits were truncated.");
            });

            test($"Mixed eax and rax uses keep the full call result ({mode})", () =>
            {
                // mov [rdi],rax; mov edx,eax; mov eax,1; syscall; ud2
                var function = Create(mode, "48890789C2B8010000000F050F0B").DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(source.Contains("unknown64_t call = main();"), source);
                const long result = 0x1234567887654321;
                var execution = new AstExecution(function.Body, 0xA000,
                    callResults: new Dictionary<string, long> { ["main"] = result });
                assert(execution.Memory[0xA000] == result && execution.Syscalls.Single()[3] == unchecked((uint)result),
                    "Narrowing one use changed the full-width store.");
            });

            test($"A narrowed result keeps zero extension when a 64-bit argument consumes it ({mode})", () =>
            {
                var function = Create(mode, "89C2B8010000000F050F0B").DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(source.Contains("int32_t call = main();") && source.Contains("(uint32_t)(call)")
                    && !source.Contains("& 0xFFFFFFFF"), source);
                var execution = new AstExecution(function.Body,
                    callResults: new Dictionary<string, long> { ["main"] = -1 });
                assert(execution.Syscalls.Single()[3] == uint.MaxValue, "Write's 64-bit count was sign-extended.");
            });

            test($"Exit group also consumes a 32-bit status without a mask ({mode})", () =>
            {
                var function = Create(mode, "89C7B8E70000000F050F0B").DecompileFunction("_start")!;
                var source = new SourceCodeBuilder().Build(function);
                assert(source.Contains("__syscall(0xE7, call);") && !source.Contains("& 0xFFFFFFFF"), source);
                var execution = new AstExecution(function.Body,
                    callResults: new Dictionary<string, long> { ["main"] = -1 });
                assert(execution.Syscalls.Single()[1] == -1, "Exit group lost the signed 32-bit status.");
            });
        }

        foreach (var type in new TypeInfo[] { new IntType(true, 4), new IntType(false, 8),
                     new PointerType(new IntType(true, 1), 8) })
        {
            test($"Declared call return type survives a low-register use ({type})", () =>
            {
                var result = new NamedValue("call", 1, new UnknownType(8));
                var call = new Call(result, new TargetAbsolute(new Const(false, 8, 0x402000)),
                    FrozenDictionary<Register, Value>.Empty)
                {
                    FunctionTarget = new Function("declared", 0x402000) { HasSignature = true, ReturnType = type }
                };
                var mask = new BinaryOperation(BinaryOperation.Operator.And,
                    new NamedValue("low", 1, new IntType(false, 4)), result, new Const(false, 8, 0xFFFFFFFF));
                result.UsedBy.Add(mask);
                var function = new Function("caller", 0x401000)
                {
                    Blocks = [new BasicBlock(0x401000, [], [(call, 0x401000), (mask, 0x401005)],
                        (new Return(mask.Result), 0x401007))],
                    Values = [result, mask.Result]
                };
                CallResultTypeResolver.Run([function]);
                CallResultTypeResolver.InferResultWidths([function]);
                assert(call.Result!.Type == type && ReferenceEquals(mask.Lhs, call.Result),
                    "A call-site width observation overrode the declared return type or left an old use.");
                assert(result.UsedBy.Count == 0 && ReferenceEquals(function.Values[0], call.Result),
                    "Retyping left stale result references.");
            });
        }
    }

    internal static Decompiler Create(DecompilationMode mode, string suffix = "89C7B83C0000000F050F0B")
    {
        // call main; mov edi,eax; mov eax,60; syscall; ud2; main: mov eax,42; ret
        var start = Convert.FromHexString("E81B000000" + suffix);
        var main = Convert.FromHexString("B82A000000C3");
        var bytes = Enumerable.Repeat((byte)0x90, 32 + main.Length).ToArray();
        start.CopyTo(bytes, 0);
        main.CopyTo(bytes, 32);
        var file = new ElfFile
        {
            Path = "call-result-width",
            Is64Bit = true,
            IsLittleEndian = true,
            Architecture = ElfArch.x64,
            EntryPoint = 0x401000
        };
        file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
        file.Sections.Add(new ElfSection(new ElfSectionHeader
        {
            Address = file.EntryPoint,
            Size = (ulong)bytes.Length,
            Flags = 6,
            Type = 1
        }, ".text", bytes));
        file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
        file.SetFunctions([new("_start", 0x401000, 1, (ulong)start.Length), new("main", 0x401020, 1, (ulong)main.Length)]);
        foreach (var function in file.Functions)
            file.Symbols.Add(new ElfSymbol(function.Name, new ElfSymbolEntry
            {
                Section = 1,
                Address = function.Address,
                Size = function.Size,
                Info = 0x12
            }));

        var decompiler = new Decompiler(file);
        decompiler.Run(mode);
        return decompiler;
    }
}
