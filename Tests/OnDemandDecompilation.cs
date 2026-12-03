using RevZ.Core.AI.MCP;
using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;

namespace RevZ.RegressionTests;

internal static class OnDemandDecompilation
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("IR source is available in eager and on-demand mode and follows function renames", () =>
        {
            foreach (var mode in new[] { DecompilationMode.All, DecompilationMode.OnDemand })
            {
                var decompiler = Create(mode);
                var source = decompiler.GetFunctionIr("helper");
                assert(source is not null && source.Contains("FUNCTION: helper") && source.Contains("LABEL_"),
                    "The function IR is missing.");

                if (mode == DecompilationMode.OnDemand)
                    assert(decompiler.Ast.RootNodes.Count == 1, "Reading one IR body decompiled unrelated functions.");

                assert(decompiler.RenameFunction("helper", "renamed_helper", out var error), error);
                assert(decompiler.GetFunctionIr("renamed_helper")?.Contains("FUNCTION: renamed_helper") == true,
                    "Renaming a function lost its IR.");
                assert(decompiler.GetFunctionIr("helper") is null, "The old function name retained stale IR.");
                assert(decompiler.GetFunctionIr("missing") is null, "Unknown functions must not return another function's IR.");
            }
        });

        test("On-demand analysis discovers functions without building their ASTs", () =>
        {
            var decompiler = Create(DecompilationMode.OnDemand);
            assert(decompiler.Asm.Count == 4, "Disassembly must be available for every function.");
            assert(decompiler.Ast.RootNodes.Count == 0, "On-demand initialization built function bodies.");
            assert(decompiler.GetFunctionNames().Count == 4, "Unopened functions are missing from the catalog.");
            assert(decompiler.DecompileFunction("missing") is null, "Unknown function should not be decompiled.");
        });

        test("Concurrent on-demand requests reuse one function body", () =>
        {
            var decompiler = Create(DecompilationMode.OnDemand);
            var requests = Enumerable.Range(0, 8).Select(_ => decompiler.DecompileFunctionAsync("main")).ToArray();
            var nodes = Task.WhenAll(requests).GetAwaiter().GetResult();
            assert(nodes[0] is not null && nodes.All(node => ReferenceEquals(nodes[0], node)), "The body was built more than once.");
            assert(decompiler.Ast.RootNodes.Count == 1, "Opening main decompiled unrelated functions.");
            assert(Source(nodes[0]!).Contains("helper(0x5)"), "A call to an unopened function lost its arguments.");
        });

        test("On-demand and eager decompilation produce identical source including recursive calls", () =>
        {
            var eager = Create(DecompilationMode.All);
            var lazy = Create(DecompilationMode.OnDemand);
            var main = lazy.DecompileFunction("main");
            lazy.DecompileFunction("recursive");
            var all = lazy.DecompileAll();
            assert(ReferenceEquals(main, lazy.DecompileFunction("main")), "Export replaced an existing function body.");
            assert(all.Count == 4 && lazy.DecompileAll().Count == 4, "Export duplicated or omitted functions.");

            foreach (var function in eager.DecompileAll())
                assert(Source(function) == Source(lazy.DecompileFunction(function.Symbol.Name)!),
                    $"Source differs for {function.Symbol.Name}.");
        });

        test("Renaming functions preserves lazy callers and rejects unopened name collisions", () =>
        {
            var lazy = Create(DecompilationMode.OnDemand);
            assert(!lazy.RenameFunction("helper", "unopened", out _), "An unopened function name was overwritten.");
            assert(lazy.Ast.RootNodes.Count == 0, "A rejected rename decompiled a function.");
            assert(lazy.RenameFunction("helper", "renamed_helper", out var error), error);
            assert(lazy.Ast.RootNodes.Count == 1, "Renaming one function decompiled the whole binary.");
            assert(Source(lazy.DecompileFunction("main")!).Contains("renamed_helper(0x5)"), "A lazy caller uses a stale callee name.");
            assert(lazy.GetFunctionNames().Contains("renamed_helper") && !lazy.GetFunctionNames().Contains("helper"),
                "The function catalog was not renamed.");
        });

        test("Agent tools list unopened functions and decompile only the requested function", () =>
        {
            var lazy = Create(DecompilationMode.OnDemand);
            RevZTools.SetDecompiler(lazy);
            var tools = new RevZTools();
            assert(tools.GetFunctionsCount() == 4 && lazy.Ast.RootNodes.Count == 0, "Listing functions triggered decompilation.");
            assert(tools.GetDecompiledFunction("helper").Contains("helper("), "The agent cannot decompile an unopened function.");
            assert(lazy.Ast.RootNodes.Count == 1, "Agent decompilation included unrelated functions.");
        });

        test("On-demand analysis retains automatic endbr64 discovery in stripped binaries", () =>
        {
            var file = Fixture();
            file.Symbols.Clear();
            file.SetFunctions([]);
            var lazy = new Decompiler(file);
            lazy.Run(DecompilationMode.OnDemand);
            assert(file.Functions.Any(function => function.Address == 0x401020), "endbr64 function was not discovered.");
            assert(lazy.Ast.RootNodes.Count == 0, "Stripped function discovery built ASTs.");
        });
    }

    private static string Source(FunctionNode node)
        => new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(node);

    private static Decompiler Create(DecompilationMode mode)
    {
        var decompiler = new Decompiler(Fixture());
        decompiler.Run(mode);
        return decompiler;
    }

    private static ElfFile Fixture()
    {
        var file = new ElfFile
        {
            Path = "on-demand-fixture",
            Is64Bit = true,
            IsLittleEndian = true,
            Architecture = ElfArch.x64,
            EntryPoint = 0x401000
        };
        var code = Enumerable.Repeat((byte)0x90, 64).ToArray();
        var bodies = new[]
        {
            ("main", 0, "BF05000000E806000000C3"),
            ("helper", 16, "8D4702C3"),
            ("unopened", 32, "F30F1EFAB82A000000C3"),
            ("recursive", 48, "85FF740983EF01E8F4FFFFFFC331C0C3")
        };
        var functions = new List<ElfFunction>();

        foreach (var (name, offset, hex) in bodies)
        {
            var bytes = Convert.FromHexString(hex);
            bytes.CopyTo(code, offset);
            var function = new ElfFunction(name, file.EntryPoint + (ulong)offset, 1, (ulong)bytes.Length);
            functions.Add(function);
            file.Symbols.Add(new ElfSymbol(name, new ElfSymbolEntry
            {
                Section = 1,
                Address = function.Address,
                Size = function.Size,
                Info = 0x12
            }));
        }

        file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
        file.Sections.Add(new ElfSection(new ElfSectionHeader
        {
            Address = file.EntryPoint,
            Size = (ulong)code.Length,
            Flags = 6,
            Type = 1
        }, ".text", code));
        file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
        file.SetFunctions(functions.ToArray());
        return file;
    }
}
