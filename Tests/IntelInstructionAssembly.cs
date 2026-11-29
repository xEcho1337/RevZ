using Gee.External.Capstone;
using Gee.External.Capstone.X86;
using RevZ.Core.Patching;

namespace RevZ.RegressionTests;

internal static class IntelInstructionAssembly
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        byte[] Assemble(string text, int bits = 64, ulong address = 0x401000)
            => IntelInstructionAssembler.Assemble(text, bits, address);

        test("Assembly input encodes cmp eax, eax as one two-byte instruction", () =>
        {
            var bytes = Assemble("CMP EAX, EAX");
            using var decoder = CapstoneDisassembler.CreateX86Disassembler(X86DisassembleMode.Bit64);
            var decoded = decoder.Disassemble(bytes, 0x401000).Single();
            assert(bytes.Length == 2 && decoded.Mnemonic == "cmp" && decoded.Operand == "eax, eax",
                "Self-comparison must fit the original test eax, eax.");
        });

        test("Assembly input encodes registers, signed and unsigned immediates and instruction prefixes", () =>
        {
            foreach (var (text, hex) in new[]
            {
                ("mov eax, 0x12345678", "B878563412"),
                ("mov edi, 9", "BF09000000"),
                ("cmp ecx, -1", "83F9FF"),
                ("mov al, 255", "B0FF"),
                ("mov eax, 0xffffffff", "B8FFFFFFFF"),
                ("rep stosb", "F3AA"),
                ("syscall", "0F05")
            })
                assert(Convert.ToHexString(Assemble(text)) == hex, $"Unexpected encoding for {text}.");
        });

        test("Assembly input respects the ELF instruction mode", () =>
        {
            assert(Assemble("inc eax", 32).Length == 1, "Expected the 32-bit one-byte inc encoding.");
            assert(Assemble("inc eax", 64).Length == 2, "Expected the 64-bit two-byte inc encoding.");
        });

        test("Assembly input computes relative branches at the instruction address", () =>
        {
            assert(Convert.ToHexString(Assemble("jmp 0x401010")) == "EB0E", "Short branch target is wrong.");
            assert(Convert.ToHexString(Assemble("jne 0x401010")) == "750E", "Conditional target is wrong.");
            assert(Convert.ToHexString(Assemble("jmp near 0x401010")) == "E90B000000", "Near branch target is wrong.");
            assert(Assemble("jmp 0x500000").Length == 5, "A distant branch must use the near encoding.");
        });

        test("Assembly input preserves memory widths, scaled indexes, segments and RIP displacements", () =>
        {
            foreach (var (text, hex) in new[]
            {
                ("mov eax, dword ptr [rax + rcx*4 - 0x10]", "8B4488F0"),
                ("mov eax, dword ptr fs:[rax]", "648B00"),
                ("cmp byte ptr [rax], 1", "803801"),
                ("mov eax, dword ptr [rip + 0x1234]", "8B0534120000"),
                ("mov eax, dword ptr [rip - 0x20]", "8B05E0FFFFFF")
            })
                assert(Convert.ToHexString(Assemble(text)) == hex, $"Memory encoding changed for {text}.");
        });

        test("Assembly input rejects directives, multiple instructions, invalid operands and overflowing immediates", () =>
        {
            foreach (var text in new[]
            {
                "", "db 0x90", "cmp eax,eax; nop", "nop\nnop", "here: nop", "unknown eax",
                "mov al, 256", "mov eax, 0x100000000", "add eax, -2147483649", "mov eax, 0x",
                "mov eax, [rax+rbx+rcx]", "mov eax, [rax++rcx]", "mov eax, [rip+rip]", "mov ah, r8b"
            })
            {
                try
                {
                    Assemble(text);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                throw new Exception($"Invalid assembly was accepted: {text}");
            }
        });
    }
}
