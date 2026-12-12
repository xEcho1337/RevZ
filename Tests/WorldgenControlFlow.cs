using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;

namespace RevZ.RegressionTests;

internal static class WorldgenControlFlow
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        var function = Create();

        test("Worldgen 0x402910 structures a bottom-header loop and its shared returning epilogues", () =>
        {
            var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(function);
            assert(source.Contains("while (") && !source.Contains("goto ") && !source.Contains("LABEL_"),
                "The lookup loop and shared insertion/growth regions retained jumps.");
            assert(source.Split("realloc(").Length == 2, "The shared allocation region was duplicated.");
        });

        foreach (var collisions in new[] { 0, 1, 3 })
            foreach (var existing in new[] { false, true })
            {
                test($"Worldgen lookup preserves probing and update/insert writes (collisions={collisions}, existing={existing})", () =>
                {
                    var scenario = new Scenario(count: 4, capacity: 8);
                    var bucket = scenario.InitialBucket;

                    for (var index = 0; index < collisions; index++)
                    {
                        scenario.Memory[Scenario.Buckets + bucket * 4] = index + 1;
                        scenario.Memory[Scenario.Entries + index * 8] = scenario.Key + index + 1;
                        bucket = (bucket + 1) & 15;
                    }

                    if (existing)
                    {
                        scenario.Memory[Scenario.Buckets + bucket * 4] = 4;
                        scenario.Memory[Scenario.Entries + 3 * 8] = scenario.Key;
                    }

                    var execution = scenario.Execute(function);
                    var entry = existing ? 3 : 4;
                    assert(execution.ReturnValue == 1 && execution.Calls.Count == 0, "Lookup took the wrong exit.");
                    assert(execution.Memory[Scenario.Entries + entry * 8 + 4] == 7, "The selected entry was not updated.");
                    assert(execution.Memory[Scenario.Context + 0x40] == (existing ? 4 : 5), "The entry count changed incorrectly.");

                    if (!existing)
                    {
                        assert(execution.Memory[Scenario.Entries + entry * 8] == scenario.Key, "The inserted key changed.");
                        assert(execution.Memory[Scenario.Buckets + bucket * 4] == 5, "The wrong probe bucket was filled.");
                    }
                });
            }

        foreach (var initialCapacity in new[] { 0, 4 })
            foreach (var allocationSucceeds in new[] { false, true })
            {
                test($"Worldgen growth rejoins the insertion epilogue (capacity={initialCapacity}, success={allocationSucceeds})", () =>
                {
                    var scenario = new Scenario(initialCapacity, initialCapacity);
                    var execution = scenario.Execute(function, allocationSucceeds ? Scenario.GrownEntries : 0);
                    assert(execution.Calls.SequenceEqual(["realloc"]), "Allocation must run exactly once.");
                    assert(execution.ReturnValue == (allocationSucceeds ? 1 : 0), "Allocation failure/success took the wrong return.");
                    assert(execution.Memory[Scenario.Context + 0x40] == initialCapacity + (allocationSucceeds ? 1 : 0),
                        "Failed allocation inserted an entry or successful allocation skipped insertion.");

                    if (allocationSucceeds)
                    {
                        assert(execution.Memory[Scenario.Context + 0x44] == (initialCapacity == 0 ? 32768 : initialCapacity * 2),
                            "The capacity join selected the wrong growth size.");
                        assert(execution.Memory[Scenario.Context + 0x30] == Scenario.GrownEntries, "The new allocation was not saved.");
                        assert(execution.Memory[Scenario.GrownEntries + initialCapacity * 8] == scenario.Key,
                            "Insertion did not use the reallocated buffer.");
                        assert(execution.Memory[Scenario.GrownEntries + initialCapacity * 8 + 4] == 7,
                            "Growth did not preserve the inserted value across the call.");
                        assert(execution.Memory[Scenario.Buckets + scenario.InitialBucket * 4] == initialCapacity + 1,
                            "Growth did not update the selected bucket.");
                    }
                });
            }

        test("Worldgen full-table exit preserves memory and skips allocation", () =>
        {
            var scenario = new Scenario(count: 8, capacity: 8);
            var execution = scenario.Execute(function);
            assert(execution.ReturnValue == 0 && execution.Calls.Count == 0, "A full table must reject insertion.");
            assert(scenario.Memory.All(pair => execution.Memory[pair.Key] == pair.Value), "The rejection path modified the table.");
        });

        foreach (var (parameter, value) in new[] { ("param1", 512L), ("param2", 96L), ("param3", 512L), ("param4", 19L) })
        {
            test($"Worldgen bounds guard returns before lookup ({parameter})", () =>
            {
                var scenario = new Scenario(count: 4, capacity: 8);
                scenario.Parameters[parameter] = value;
                var execution = scenario.Execute(function);
                assert(execution.ReturnValue == 0 && execution.Calls.Count == 0, "An invalid coordinate or value passed the guard.");
                assert(scenario.Memory.All(pair => execution.Memory[pair.Key] == pair.Value), "The guard path modified the table.");
            });
        }
    }

    private sealed class Scenario
    {
        public const long Context = 0x200000;
        public const long Buckets = 0x300000;
        public const long Entries = 0x400000;
        public const long GrownEntries = 0x500000;
        public long Key => 2 * 96 + 3;
        public long InitialBucket => (Key * 0x9E3779B1 & 0xFFFFFFFF) & 15;
        public Dictionary<string, long> Parameters { get; } = new()
        {
            ["param0"] = Context,
            ["param1"] = 2,
            ["param2"] = 3,
            ["param3"] = 0,
            ["param4"] = 7,
        };
        public Dictionary<long, long> Memory { get; } = [];

        public Scenario(long count, long capacity)
        {
            Memory[Context + 0x30] = Entries;
            Memory[Context + 0x38] = Buckets;
            Memory[Context + 0x40] = count;
            Memory[Context + 0x44] = capacity;
            Memory[Context + 0x48] = 16;

            for (var index = 0; index < 16; index++)
                Memory[Buckets + index * 4] = 0;
        }

        public AstExecution Execute(FunctionNode function, long allocation = 0)
            => new(function.Body, memory: Memory, parameters: Parameters,
                callResults: new Dictionary<string, long> { ["realloc"] = allocation });
    }

    private static FunctionNode Create()
    {
        // worldgen, func0x402910: probe/update, insert, and realloc paths share returning epilogues.
        var bytes = Convert.FromHexString(
            "89F009C83DFF0100000F879100000083FA5F0F87880000004180F8120F877E00000053C1E10901F18D0C49" +
            "4883EC20C1E1058B4748488B773801D1448D48FF89C369C1B179379E4421C889C24C8D1C95000000008B1496" +
            "85D2744D4C8B5730EB260F1F400066662E0F1F84000000000083C0014421C889C24C8D1C95000000008B1496" +
            "85D2742183EA01413B0CD275E0458844D2044883C420B8010000005BC331C0C30F1F44000089D88B5740D1E8" +
            "39C2732D4989F9488B7F30413B5144743089D083C20148C704C700000000890CC7448844C704418951404289141E" +
            "EBB6904883C42031C05BC30F1F84000000000085D2745B8D34124889F248C1E603448844241F4C894C241089542418" +
            "4C895C2408894C2404E846DAFFFF4889C74885C074BE4C8B4C24108B542418440FB644241F4C8B5C2408498B7138" +
            "8B4C24044189514449894130418B5140E971FFFFFFBE00000400BA00800000EBA30F1F440000");
        var file = new ElfFile
        {
            Path = "worldgen-control-flow-fixture",
            Is64Bit = true,
            IsLittleEndian = true,
            Architecture = ElfArch.x64,
        };
        file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
        file.Sections.Add(new ElfSection(new ElfSectionHeader
        {
            Address = 0x402910,
            Size = (ulong)bytes.Length,
            Flags = 6,
            Type = 1,
        }, ".text", bytes));
        file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
        file.SetFunctions([new("worldgen_insert", 0x402910, 1, (ulong)bytes.Length)]);
        file.Symbols.Add(new ElfSymbol("worldgen_insert", new ElfSymbolEntry
        {
            Section = 1,
            Address = 0x402910,
            Size = (ulong)bytes.Length,
            Info = 0x12,
        }));
        file.Relocations[0x400470] = "realloc";
        var decompiler = new Decompiler(file);
        decompiler.Run();
        return decompiler.Ast.GetFunctionNode("worldgen_insert")!;
    }
}
