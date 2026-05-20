using System.Collections.Generic;
using Revbro.Core.Elf.Section;

namespace Revbro.Core.Elf.Revbro;

public interface IDisassembler
{
    List<Instruction> Disassemble(ElfArch arch, ElfSection section, long baseAddress);
}