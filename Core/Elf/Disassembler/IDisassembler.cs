using System.Collections.Generic;
using Disassembler.Core.Section;

namespace Disassembler.Core.Elf.Disassembler;

public interface IDisassembler
{
    List<Instruction> Disassemble(ElfArch arch, ElfSection section);
}