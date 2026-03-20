using System;
using System.IO;
using System.Xml.Serialization;

namespace Disassembler.Core.Elf.Operations.Impl;

public class Group1Operation : IOperation
{
    public Instruction Read(int extended, BinaryReader reader)
    {
        var val = reader.ReadByte();
        var imm8 = reader.ReadSByte(); // signed

        var mod = (val >> 6) & 3;
        var reg = (val >> 3) & 7; // operation
        var rm  = val & 7;
        
        var mnemonic = reg switch
        {
            0 => "add",
            1 => "or",
            2 => "adc",
            3 => "sbb",
            4 => "and",
            5 => "sub",
            6 => "xor",
            7 => "cmp",
            _ => throw new Exception("Invalid group1 op")
        };
        
        var rexW = (extended & 0b1000) != 0;
        var rexB = (extended & 0b001) != 0;
        
        var size = rexW ? 64 : 32;
        var rmOperand = RegisterOperand.FromVal(rm, rexB, size);

        IOperand dest;

        if (mod == 3) dest = rmOperand;
        else
        {
            long displacement = mod switch
            {
                1 => reader.ReadSByte(),
                2 => reader.ReadInt32(),
                _ => 0
            };

            dest = new MemoryOperand(
                rmOperand.Register,
                null,
                null,
                1,
                displacement,
                size
            );
        }

        return new Instruction(0, mnemonic, [dest, new ImmediateOperand(imm8, 8)]);
    }
}