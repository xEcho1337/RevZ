using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;

namespace RevZ.RegressionTests;

internal static class WorldgenTraceControlFlow
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        var function = Create();
        var paths = new (int X, int Y, int EndX, int EndY)[]
        {
            (2, 2, 18, 9), (18, 9, 2, 2), (4, 18, 8, 2), (8, 2, 4, 18), (12, 12, 12, 12),
            (2, 10, 20, 10), (20, 10, 2, 10), (10, 2, 10, 20), (10, 20, 10, 2),
        };

        test("Worldgen 0x401980 recovers its middle-header loop and nested shared tails", () =>
        {
            var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(function);
            assert(source.Contains("while (") && !source.Contains("goto ") && !source.Contains("LABEL_"),
                "A reducible loop retained jumps into nested branches.");
            assert(function.Parameters.Length == 6, "The six SysV inputs were not preserved.");
            assert(!source.Contains("unknown_") && !source.Contains("if (0x0)"), "Instruction conditions were replaced with unknown or zero values.");
        });

        // Expected returns and FNV-1a hashes come from executing the original x86-64
        // bytes under Rosetta, independent of the IR, AST, and test interpreter.
        foreach (var row in NativeResults.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var values = row.Trim().Split(',').Select(ulong.Parse).ToArray();
            var path = paths[(int)values[0]];
            var mode = (int)values[1];
            var paint = (int)values[2];
            test($"Worldgen trace matches native execution (path={values[0]}, grid={mode}, paint={paint})", () =>
            {
                const long context = 0x200000;
                const long grid = 0x300000;
                var memory = new Dictionary<long, long> { [context] = grid };

                for (var y = 0; y < 32; y++)
                    for (var x = 0; x < 32; x++)
                        memory[grid + y * 512 + x] = Cell(x, y, mode);

                var parameters = new Dictionary<string, long>
                {
                    ["param0"] = context,
                    ["param1"] = path.X,
                    ["param2"] = path.Y,
                    ["param3"] = path.EndX,
                    ["param4"] = path.EndY,
                    ["param5"] = paint,
                };
                var execution = new AstExecution(function.Body, memory: memory, parameters: parameters);
                assert(execution.ReturnValue == (long)values[3], "The trace returned a different result from native code.");
                var hash = 14695981039346656037UL;

                for (var y = 0; y < 32; y++)
                    for (var x = 0; x < 32; x++)
                        hash = unchecked((hash ^ (byte)execution.Memory[grid + y * 512 + x]) * 1099511628211UL);

                assert(hash == values[4], "The trace wrote different grid cells or values from native code.");
            });
        }
    }

    private static int Cell(int x, int y, int mode)
        => mode switch
        {
            0 => 1,
            1 => 0,
            2 => (x + y) % 3 == 0 ? 0 : (x * 7 + y * 11) % 24 + 1,
            _ => x % 2 == 0 ? 0 : 1,
        };

    private static FunctionNode Create()
    {
        var bytes = Convert.FromHexString(
            "89C8415729F041564589CE415541545589CD89C1F7D9534889FB89D70F48C84489C029D04189C144894424FC" +
            "41F7D9440F48C84531ED39F5410F9FC54531E44139D0410F9FC489CA4589CA4531C0478D6C2DFF478D6424FF" +
            "4429CA4531DB41F7DAEB490F1F4400004531C04585F60F857C00000039EE750A3B7C24FC0F84C60000008D04" +
            "124189D74529CF4139C2410F4CD7468D3C2E410F4CF739C1448D3C0A410F4FD7468D3C27410F4FFF89F8C1E0" +
            "0901F04898480303440FB6384584FF75A74183C3014183C0014183FB0774694183F80474634585F6749A4189" +
            "F74109FF4181FFFF010000778BC6000FEB8666904189F04109F84181F8FF01000076114531C0E96DFFFFFF66" +
            "0F1F8400000000004180FF12771A49C7C03FCFF8FF4D0FA3F873DC669066662E0F1F840000000000C60005EB" +
            "CA0F1F005B31C05D415C415D415E415FC30F1F005BB8010000005D415C415D415E415FC30F1F840000000000");
        var file = new ElfFile
        {
            Path = "worldgen-trace-control-flow-fixture",
            Is64Bit = true,
            IsLittleEndian = true,
            Architecture = ElfArch.x64,
        };
        file.Sections.Add(new ElfSection(new ElfSectionHeader(), "", []));
        file.Sections.Add(new ElfSection(new ElfSectionHeader
        {
            Address = 0x401980,
            Size = (ulong)bytes.Length,
            Flags = 6,
            Type = 1,
        }, ".text", bytes));
        file.SectionHeaders.AddRange(file.Sections.Select(section => section.Header));
        file.SetFunctions([new("worldgen_trace", 0x401980, 1, (ulong)bytes.Length)]);
        file.Symbols.Add(new ElfSymbol("worldgen_trace", new ElfSymbolEntry
        {
            Section = 1,
            Address = 0x401980,
            Size = (ulong)bytes.Length,
            Info = 0x12,
        }));
        var decompiler = new Decompiler(file);
        decompiler.Run();
        return decompiler.Ast.GetFunctionNode("worldgen_trace")!;
    }

    private const string NativeResults = """
        0,0,0,1,17479198609009211173
        0,0,1,1,2984151332541049537
        0,1,0,0,5897611217847481125
        0,1,1,0,5001407634830282884
        0,2,0,1,6397355115931125724
        0,2,1,1,17772240542130557526
        0,3,0,0,5592413731152280357
        0,3,1,0,15741586955011775845
        1,0,0,1,17479198609009211173
        1,0,1,1,6239433439948905665
        1,1,0,0,5897611217847481125
        1,1,1,0,5072866156209663756
        1,2,0,1,6397355115931125724
        1,2,1,1,8007777734624552005
        1,3,0,0,5592413731152280357
        1,3,1,0,17859624440192588629
        2,0,0,1,17479198609009211173
        2,0,1,1,13973251579296844009
        2,1,0,0,5897611217847481125
        2,1,1,0,14885744833285576410
        2,2,0,1,6397355115931125724
        2,2,1,1,8457808661482093265
        2,3,0,0,5592413731152280357
        2,3,1,0,6793443491987408061
        3,0,0,1,17479198609009211173
        3,0,1,1,7922326845942869921
        3,1,0,0,5897611217847481125
        3,1,1,0,11986820447946493194
        3,2,0,0,6397355115931125724
        3,2,1,0,15582121881404723941
        3,3,0,0,5592413731152280357
        3,3,1,0,2811448170626837853
        4,0,0,1,17479198609009211173
        4,0,1,1,5690470295621722217
        4,1,0,1,5897611217847481125
        4,1,1,1,14220130918250059450
        4,2,0,1,6397355115931125724
        4,2,1,1,4449382726751903863
        4,3,0,1,5592413731152280357
        4,3,1,1,421296159124675546
        5,0,0,1,17479198609009211173
        5,0,1,1,4150463004472420473
        5,1,0,0,5897611217847481125
        5,1,1,0,17540508736016599300
        5,2,0,0,6397355115931125724
        5,2,1,0,13610157686061554763
        5,3,0,0,5592413731152280357
        5,3,1,0,10421260682955676005
        6,0,0,1,17479198609009211173
        6,0,1,1,4150463004472420473
        6,1,0,0,5897611217847481125
        6,1,1,0,3134378710800554308
        6,2,0,0,6397355115931125724
        6,2,1,0,14991660811924022163
        6,3,0,0,5592413731152280357
        6,3,1,0,13522924415787395253
        7,0,0,1,17479198609009211173
        7,0,1,1,6492785328633306433
        7,1,0,0,5897611217847481125
        7,1,1,0,11639231287619485682
        7,2,0,0,6397355115931125724
        7,2,1,0,12423015504011387021
        7,3,0,0,5592413731152280357
        7,3,1,0,2830649731068511794
        8,0,0,1,17479198609009211173
        8,0,1,1,6492785328633306433
        8,1,0,0,5897611217847481125
        8,1,1,0,1663322299168430066
        8,2,0,0,6397355115931125724
        8,2,1,0,10671718517621631781
        8,3,0,0,5592413731152280357
        8,3,1,0,932741479703717426
        """;
}
