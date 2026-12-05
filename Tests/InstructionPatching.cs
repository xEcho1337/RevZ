using System.Buffers.Binary;
using System.Text;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Core.Elf;
using RevZ.Core.Elf.Parser;
using RevZ.Core.Patching;
using RevZ.Core.Hex;
using RevZ.Core.Decompilation;
using RevZ.Core.Decompilation.x86;
using RevZ.Core.Analysis;
using RevZ.Core.AI.MCP;
using System.Text.Json;

namespace RevZ.RegressionTests;

internal static class InstructionPatching
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        void Reject(Action action, string input = "")
        {
            try
            {
                action();
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or InvalidDataException)
            {
                return;
            }

            throw new Exception($"An invalid patch was accepted: {input}");
        }

        foreach (var is64Bit in new[] { false, true })
            foreach (var pie in new[] { false, true })
            {
                test($"Single-instruction patch preserves ELF layout (64-bit={is64Bit}, PIE={pie})", () =>
                {
                    using var fixture = new Fixture(is64Bit, pie);
                    var patcher = fixture.Patcher();
                    var replacement = patcher.ParseBytes("31 c0");
                    assert(patcher.Preview(replacement) == "xor eax, eax", "Wrong preview.");
                    var output = patcher.Apply(replacement);
                    assert(patcher.FileOffset == 0x100 && output.Length == fixture.Image.Length, "ELF mapping or size changed.");
                    var expected = fixture.Image.ToArray();
                    expected[0x100] = 0x31;
                    assert(output.SequenceEqual(expected), "Bytes outside the selected instruction changed.");
                    assert(fixture.Image[0x100] == 0x85, "Patch mutated the original image.");
                });
            }

        test("Instruction patch rejects wrong lengths, multiple instructions and incomplete decoding", () =>
        {
            using var fixture = new Fixture();
            var patcher = fixture.Patcher();
            foreach (var hex in new[] { "90", "4885C0", "9090", "900F", "0F38", "0F", "", "GG C0", "8 5C", "?? ??" })
                Reject(() => patcher.Apply(patcher.ParseBytes(hex)), hex);
            Reject(() => patcher.Apply([0x90]));
            Reject(() => patcher.Apply([0x48, 0x85, 0xC0]));
        });

        test("Instruction patch decodes branches at their original address", () =>
        {
            using var fixture = new Fixture();
            var patcher = fixture.Patcher();
            assert(patcher.Preview([0xEB, 0x05]) == $"jmp 0x{fixture.File.EntryPoint + 7:x}",
                "Relative target was decoded without the instruction address.");
        });

        test("Instruction patch rejects stale bytes and non-executable mappings", () =>
        {
            using var fixture = new Fixture();
            fixture.Image[0x100] = 0x31;
            Reject(() => fixture.Patcher());
            fixture.Image[0x100] = 0x85;
            fixture.File.Sections[1].Header.Flags = 2;
            Reject(() => fixture.Patcher());
            fixture.File.Sections[1].Header.Flags = 6;
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.Image.AsSpan(68), 4); // PF_R, no PF_X
            Reject(() => fixture.Patcher());
        });

        test("Instruction patch rejects unmapped tails and truncated program headers", () =>
        {
            using var fixture = new Fixture();
            BinaryPrimitives.WriteUInt64LittleEndian(fixture.Image.AsSpan(64 + 32), 1); // p_filesz
            Reject(() => fixture.Patcher());
            BinaryPrimitives.WriteUInt64LittleEndian(fixture.Image.AsSpan(32), ulong.MaxValue); // e_phoff
            Reject(() => fixture.Patcher());
        });

        test("Instruction patch rejects loader relocations overlapping the instruction", () =>
        {
            using var fixture = new Fixture();
            var relocation = new byte[24];
            BinaryPrimitives.WriteUInt64LittleEndian(relocation, fixture.File.EntryPoint + 1);
            BinaryPrimitives.WriteUInt64LittleEndian(relocation.AsSpan(8), 8); // R_X86_64_RELATIVE
            fixture.File.Sections.Add(new ElfSection(new ElfSectionHeader
            {
                Type = 4,
                Size = 24,
                EntrySize = 24
            }, ".rela.dyn", relocation));
            Reject(() => fixture.Patcher());
        });

        test("Saved instruction patch can be reopened, preserves permissions and supports another patch", () =>
        {
            using var fixture = new Fixture();
            var outputPath = Path.Combine(fixture.Directory, "patched.elf");

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(fixture.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var output = fixture.Patcher().Apply([0x31, 0xC0]);
            InstructionPatcher.SaveAsync(outputPath, output, fixture.Path).GetAwaiter().GetResult();
            assert(File.ReadAllBytes(fixture.Path).SequenceEqual(fixture.Image), "Source ELF was overwritten.");
            assert(File.ReadAllBytes(outputPath).SequenceEqual(output), "Saved bytes differ from the patch.");

            if (!OperatingSystem.IsWindows())
                assert(File.GetUnixFileMode(outputPath) == File.GetUnixFileMode(fixture.Path), "Executable permissions changed.");

            var parser = new ElfParser(outputPath);
            parser.TraversePipeline();
            var decompiler = parser.CreateDecompiler();
            decompiler.Run();
            var instruction = decompiler.Asm.Values.SelectMany(value => value).First();
            assert(instruction.Mnemonic == "xor" && instruction.Bytes.SequenceEqual(new byte[] { 0x31, 0xC0 }),
                "Reopened ELF disassembly is stale.");
            var second = new InstructionPatcher(decompiler.File, output, instruction).Apply([0x85, 0xC0]);
            InstructionPatcher.SaveAsync(outputPath, second, outputPath).GetAwaiter().GetResult();
            assert(File.ReadAllBytes(outputPath).SequenceEqual(fixture.Image), "Second patch lost changes or corrupted the ELF.");
            assert(!System.IO.Directory.GetFiles(fixture.Directory, ".revz-*.tmp").Any(), "Temporary patch files were left behind.");
        });

        (Decompiler Decompiler, BinaryPatchSession Session) WorkingCopy(Fixture fixture, DecompilationMode mode = DecompilationMode.All)
        {
            var file = fixture.File;
            var functions = new[]
            {
                new ElfFunction("first", file.EntryPoint, 1, 6),
                new ElfFunction("second", file.EntryPoint + 6, 1, 6)
            };
            file.SetFunctions(functions);
            foreach (var function in functions)
                file.Symbols.Add(new ElfSymbol(function.Name, new ElfSymbolEntry
                {
                    Address = function.Address,
                    Size = function.Size,
                    Section = 1,
                    Info = 0x12
                }));
            var decompiler = new Decompiler(file);
            decompiler.Run(mode);
            return (decompiler, new BinaryPatchSession(decompiler, new HexDocument("original.elf", fixture.Image.ToArray(),
                [new HexSection(".text", 0x100, file.Sections[1].Data.Length, file.EntryPoint)], true)));
        }
        byte[] TwoFunctions() => Convert.FromHexString("B801000000C3B802000000C3");

        test("MCP patch tool shares the working session and refreshes binary inspection, IR and source", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (decompiler, session) = WorkingCopy(fixture);
            RevZTools.SetDecompiler(decompiler, session);
            var tools = new RevZTools();
            var registry = new RevZToolRegistry();
            var arguments = JsonSerializer.SerializeToElement(new
            {
                address = $"0x{fixture.File.EntryPoint:X}",
                assembly = "mov eax, 3"
            });
            var response = registry.ExecuteAsync(new AiToolCall("patch-test", "patch_instruction", arguments))
                .GetAwaiter().GetResult();
            assert(response.Contains("B803000000"), response);
            assert(session.PendingPatchCount == 1 && session.Document.Data.Span[0x101] == 3,
                "MCP patch did not update the shared working session.");
            assert(tools.GetBytes($"0x{fixture.File.EntryPoint:X}", 5).Hex == "B803000000",
                "MCP inspection reads stale bytes.");
            assert(tools.GetDecompiledFunction("first").Contains("0x3")
                && decompiler.GetFunctionIr("first")!.Contains("RET 3"), "Patched source or IR is stale.");

            var second = tools.PatchInstruction(fixture.File.EntryPoint.ToString(), bytes: "B8 04 00 00 00");
            assert(second.Before == "B803000000" && second.After == "B804000000",
                "A second patch lost the previous working bytes.");
            var snapshot = session.Document.Data.ToArray();
            Reject(() => tools.PatchInstruction($"0x{fixture.File.EntryPoint:X}", assembly: "nop"));
            Reject(() => tools.PatchInstruction("bad", assembly: "nop"));
            Reject(() => tools.PatchInstruction($"0x{fixture.File.EntryPoint:X}", assembly: "nop", bytes: "90"));
            assert(session.Document.Data.Span.SequenceEqual(snapshot) && session.History.Count == 2,
                "A rejected patch changed the working binary.");
            assert(File.ReadAllBytes(fixture.Path).SequenceEqual(fixture.Image), "MCP patch wrote to the source file.");
        });

        test("MCP patch tool creates a working session for standalone clients in eager and JIT modes", () =>
        {
            foreach (var mode in new[] { DecompilationMode.All, DecompilationMode.OnDemand })
            {
                using var fixture = new Fixture(code: TwoFunctions());
                var (decompiler, _) = WorkingCopy(fixture, mode);
                RevZTools.SetDecompiler(decompiler);
                var tools = new RevZTools();
                var result = tools.PatchInstruction($"0x{fixture.File.EntryPoint:X}", assembly: "mov eax, 5");
                assert(result.Functions.SequenceEqual(new[] { "first" }) && result.PendingPatchCount == 1,
                    "Standalone patch did not report the updated function.");
                assert(tools.GetDecompiledFunction("first").Contains("0x5"), "Standalone source was not rebuilt.");
                assert(File.ReadAllBytes(fixture.Path).SequenceEqual(fixture.Image), "Standalone patch overwrote the source file.");
            }
        });

        test("Patching an unopened function in JIT mode preserves the lazy cache", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (decompiler, session) = WorkingCopy(fixture, DecompilationMode.OnDemand);
            assert(decompiler.Ast.RootNodes.Count == 0, "The fixture was eagerly decompiled.");
            session.Apply(fixture.File.EntryPoint, [0xB8, 3, 0, 0, 0]);
            var patched = decompiler.DecompileFunction("first");
            assert(patched is not null && decompiler.Ast.RootNodes.Count == 1, "Patching rebuilt an unrelated function.");
            var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(patched!);
            assert(source.Contains("0x3"), "On-demand lookup returned the original unpatched body.");
            assert(decompiler.GetFunctionIr("first")?.Contains("RET 3") == true, "Patched function IR is stale.");
            decompiler.DecompileAll();
            assert(ReferenceEquals(patched, decompiler.DecompileFunction("first")), "Completing analysis discarded the patched AST.");
        });

        test("Working patch updates only the affected function and preserves names, aliases and source ELF", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (decompiler, session) = WorkingCopy(fixture);
            assert(decompiler.RenameFunction("first", "edited", out _), "Rename setup failed.");
            decompiler.StackRenames["edited"] = new() { ["stack_0x8"] = "buffer" };
            var untouched = decompiler.Ast.GetFunctionNode("second");
            var untouchedAsm = decompiler.Asm.Single(pair => pair.Key.Name == "second").Value;
            var names = session.Apply(fixture.File.EntryPoint, [0xB8, 3, 0, 0, 0]);
            assert(names.SequenceEqual(new[] { "edited" }), "Unrelated functions were rebuilt.");
            assert(ReferenceEquals(untouched, decompiler.Ast.GetFunctionNode("second"))
                && ReferenceEquals(untouchedAsm, decompiler.Asm.Single(pair => pair.Key.Name == "second").Value),
                "The unrelated function was replaced.");
            var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }
                .Build(decompiler.Ast.GetFunctionNode("edited")!);
            assert(source.Contains("0x3"), "Patched function source is stale.");
            assert(decompiler.GetFunctionIr("edited")?.Contains("RET 3") == true, "Patched function IR is stale.");
            assert(decompiler.StackRenames["edited"]["stack_0x8"] == "buffer", "Stack aliases were lost.");
            assert(new BinaryInspector(decompiler).GetBytes($"0x{fixture.File.EntryPoint:X}", 5).Hex == "B803000000",
                "Analysis still reads original section bytes.");
            assert(session.Document.Data.Span[0x101] == 3 && session.HasUnexportedChanges && session.PendingPatchCount == 1,
                "Working image or dirty state was not updated.");
            assert(File.ReadAllBytes(fixture.Path).SequenceEqual(fixture.Image), "Applying a patch wrote to the source ELF.");
            assert(session.History.Single().Before.Span.SequenceEqual(new byte[] { 0xB8, 1, 0, 0, 0 }),
                "Original bytes were not retained.");
        });

        test("Working patches accumulate and export tracks the exact saved snapshot", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (_, session) = WorkingCopy(fixture);
            session.Apply(fixture.File.EntryPoint, [0xB8, 3, 0, 0, 0]);
            session.Apply(fixture.File.EntryPoint + 6, [0xB8, 4, 0, 0, 0]);
            assert(session.PendingPatchCount == 2 && session.Document.Data.Span[0x101] == 3
                && session.Document.Data.Span[0x107] == 4, "A later patch lost earlier changes.");
            var exported = session.Document.Data.ToArray();
            session.MarkExported(exported);
            assert(!session.HasUnexportedChanges && session.History.Count == 2, "Export cleared history or retained the dirty flag.");
            session.Apply(fixture.File.EntryPoint, [0xB8, 5, 0, 0, 0]);
            session.MarkExported(exported);
            assert(session.PendingPatchCount == 1, "An older exported snapshot hid a newer patch.");
            session.Apply(fixture.File.EntryPoint, [0xB8, 3, 0, 0, 0]);
            assert(!session.HasUnexportedChanges, "Returning to exported bytes must clear the dirty flag.");
        });

        test("Patch preparation is isolated and stale or invalid patches cannot change the working binary", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (decompiler, session) = WorkingCopy(fixture);
            var originalNode = decompiler.Ast.GetFunctionNode("first");
            var first = session.Prepare(fixture.File.EntryPoint, [0xB8, 3, 0, 0, 0]);
            var stale = session.Prepare(fixture.File.EntryPoint, [0xB8, 9, 0, 0, 0]);
            assert(ReferenceEquals(originalNode, decompiler.Ast.GetFunctionNode("first"))
                && session.Document.Data.Span.SequenceEqual(fixture.Image) && session.History.Count == 0,
                "Preparation modified the active analysis.");
            session.Commit(first);
            var node = decompiler.Ast.GetFunctionNode("first");
            Reject(() => session.Commit(stale));
            Reject(() => session.Apply(fixture.File.EntryPoint, [0x90]));
            assert(session.Document.Data.Span[0x101] == 3 && ReferenceEquals(node, decompiler.Ast.GetFunctionNode("first"))
                && session.History.Count == 1, "Rejected patches changed the working state.");
        });

        test("Incremental decompilation resolves calls using existing renamed function signatures", () =>
        {
            using var fixture = new Fixture(code: TwoFunctions());
            var (decompiler, session) = WorkingCopy(fixture);
            assert(decompiler.RenameFunction("second", "helper", out _), "Rename setup failed.");
            var callee = decompiler.Ast.GetFunctionNode("helper");
            session.Apply(fixture.File.EntryPoint, [0xE8, 1, 0, 0, 0]);
            var source = new SourceCodeBuilder { CIntTypes = CTypes.IntTypesX64 }.Build(decompiler.Ast.GetFunctionNode("first")!);
            assert(source.Contains("helper()"), "The newly introduced call has no recovered name or signature.");
            assert(ReferenceEquals(callee, decompiler.Ast.GetFunctionNode("helper")), "The callee was unnecessarily rebuilt.");
        });

        test("Incremental decompilation recovers newly used function arguments", () =>
        {
            using var fixture = new Fixture(code: Convert.FromHexString("31C0C3909090B802000000C3"));
            var (decompiler, session) = WorkingCopy(fixture);
            assert(decompiler.Ast.GetFunctionNode("first")!.Parameters.Length == 0, "Expected a function without arguments.");
            session.Apply(fixture.File.EntryPoint, [0x8B, 0xC7]); // mov eax, edi
            assert(decompiler.Ast.GetFunctionNode("first")!.Parameters.Length == 1,
                "Recompilation reused the old argument list instead of analyzing the new register use.");
        });
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"revz-patch-{Guid.NewGuid():N}");
        public string Path => System.IO.Path.Combine(Directory, "original.elf");
        public byte[] Image { get; } = new byte[0x300];
        public ElfFile File { get; }
        private readonly bool _is64Bit;

        public Fixture(bool is64Bit = true, bool pie = false, byte[]? code = null)
        {
            code ??= [0x85, 0xC0, 0xC3];
            _is64Bit = is64Bit;
            System.IO.Directory.CreateDirectory(Directory);
            var address = pie ? 0x1000UL : 0x401000UL;
            using (var stream = new MemoryStream(Image))
            using (var writer = new BinaryWriter(stream))
            {
                void Word(ulong value)
                {
                    if (is64Bit)
                        writer.Write(value);
                    else
                        writer.Write((uint)value);
                }
                writer.Write(new byte[] { 0x7F, 69, 76, 70, (byte)(is64Bit ? 2 : 1), 1, 1 });
                stream.Position = 16;
                writer.Write((ushort)(pie ? ElfType.Dyn : ElfType.Exec));
                writer.Write((ushort)(is64Bit ? ElfArch.x64 : ElfArch.x86));
                writer.Write(1U);
                Word(address);
                Word(is64Bit ? 64UL : 52UL);
                Word(0x180);
                writer.Write(0U);
                writer.Write((ushort)(is64Bit ? 64 : 52));
                writer.Write((ushort)(is64Bit ? 56 : 32));
                writer.Write((ushort)1);
                writer.Write((ushort)(is64Bit ? 64 : 40));
                writer.Write((ushort)3);
                writer.Write((ushort)2);
                writer.Write(1U); // PT_LOAD

                if (is64Bit)
                    writer.Write(5U);

                Word(0x100);
                Word(address);
                Word(address);
                Word((ulong)code.Length);
                Word((ulong)code.Length);

                if (!is64Bit)
                    writer.Write(5U);

                Word(0x100);
                stream.Position = 0x100;
                writer.Write(code);
                stream.Position = 0x140;
                var names = Encoding.ASCII.GetBytes("\0.text\0.shstrtab\0");
                writer.Write(names);
                stream.Position = 0x180 + (is64Bit ? 64 : 40);
                void Section(uint name, uint type, ulong flags, ulong virtualAddress, ulong offset, ulong size)
                {
                    writer.Write(name);
                    writer.Write(type);
                    Word(flags);
                    Word(virtualAddress);
                    Word(offset);
                    Word(size);
                    writer.Write(0U);
                    writer.Write(0U);
                    Word(1);
                    Word(0);
                }
                Section(1, 1, 6, address, 0x100, (ulong)code.Length);
                Section(7, 3, 0, 0, 0x140, (ulong)names.Length);
            }
            System.IO.File.WriteAllBytes(Path, Image);
            var parser = new ElfParser(Path);
            parser.TraversePipeline();
            File = parser.CreateDecompiler().File;
        }

        public InstructionPatcher Patcher()
        {
            using var decoder = CapstoneDisassembler.CreateX86Disassembler(_is64Bit
                ? X86DisassembleMode.Bit64 : X86DisassembleMode.Bit32);
            decoder.EnableInstructionDetails = true;
            var original = RevZ.Core.Decompilation.x86.AsmInstruction.Translate(
                decoder.Disassemble(new byte[] { 0x85, 0xC0 }, (long)File.EntryPoint).Single());
            return new InstructionPatcher(File, Image, original);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
