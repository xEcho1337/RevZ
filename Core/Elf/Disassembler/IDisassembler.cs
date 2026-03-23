using System.Collections.Generic;
using Revbrrr.Core.Elf.Section;

namespace Revbrrr.Core.Elf.Revbrrr;

public interface IDisassembler
{
    List<Instruction> Disassemble(ElfArch arch, ElfSection section, long baseAddress);
}