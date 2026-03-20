using System;
using System.Collections.Generic;
using System.IO;
using Disassembler.Core.Elf.Operations;
using Disassembler.Core.Elf.Operations.Impl;
using Disassembler.Core.Elf.Section;

namespace Disassembler.Core.Elf.Disassembler.Impl;

// WIP
public class CustomDisassembler : IDisassembler
{
    private readonly Dictionary<int, IOperation> _operationsMap = new()
    {
        [0x31] = new XorOperation(),
        [0x89] = new MovOperation(),
        [0xC3] = new RetOperation(),
        [0x83] = new Group1Operation()
    };

    public CustomDisassembler()
    {
        for (var i = 0; i < 8; i++)
        {
            _operationsMap[0x50 + i] = new PushOperation(i);
            _operationsMap[0x58 + i] = new PopOperation(i);
        }
    }

    public List<Instruction> Disassemble(ElfArch arch, ElfSection section, long baseAddress)
    {
        if (arch != ElfArch.x64 && arch != ElfArch.x86)
            throw new Exception("Unsupported arch: " + arch);
        
        var addressStart = section.Header.Address;
        
        var instructions = new List<Instruction>();
        
        using var memoryStream = new MemoryStream(section.Data);
        var reader = new BinaryReader(memoryStream);
        
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            var opcode = reader.ReadByte();
            var extended = 0;
        
            if ((opcode & 0xF0) == 0x40) // 64 bit extension [0x40-0x4F]
            {
                extended = opcode;
                opcode = reader.ReadByte();
            }
            
            var filePos = (ulong) reader.BaseStream.Position;
            var address = addressStart + filePos - 1;
            
            // if no op is found then get the unknown op
            var operation = _operationsMap.GetValueOrDefault(opcode, new UnkOperation()); 
            
            var instr = operation.Read(extended, reader);
            instr.Address = address;
            
            instructions.Add(instr);
        }

        return instructions;
    }
}