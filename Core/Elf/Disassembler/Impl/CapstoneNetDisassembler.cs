using System;
using System.Collections.Generic;
using System.ComponentModel;
using Disassembler.Core.Elf.Section;
using Gee.External.Capstone;
using Gee.External.Capstone.X86;

namespace Disassembler.Core.Elf.Disassembler.Impl;

// TODO: improve support for EAX/AL registers, support for library function calls
public class CapstoneNetDisassembler : IDisassembler
{
    public List<Instruction> Disassemble(ElfArch arch, ElfSection section, long baseAddress)
    {
        const X86DisassembleMode mode = X86DisassembleMode.LittleEndian;
        using var disassembler = CapstoneDisassembler.CreateX86Disassembler(mode);

        disassembler.EnableInstructionDetails = true;
        disassembler.DisassembleSyntax = DisassembleSyntax.Intel;

        var instructions = new List<Instruction>();
        var x86Instructions = disassembler.Disassemble(section.Data, baseAddress);

        foreach (var instruction in x86Instructions)
        {
            var address = (ulong)instruction.Address;
            var mnemonic = instruction.Mnemonic.ToLower();

            var operands = new List<IOperand>();

            var details = instruction.Details;
            if (details != null)
            {
                foreach (var op in details.Operands)
                {
                    switch (op.Type)
                    {
                        // TODO: support for EAX/AL
                        case X86OperandType.Register:
                        {
                            var reg = MapRegister(op.Register.Id);
                            operands.Add(new RegisterOperand(reg, op.Size * 8));
                            break;
                        }

                        case X86OperandType.Immediate:
                        {
                            operands.Add(new ImmediateOperand(op.Immediate, op.Size * 8));
                            break;
                        }

                        case X86OperandType.Memory:
                        {
                            var mem = op.Memory;
                            
                            if (mem.Base is { Id: X86RegisterId.X86_REG_RIP })
                            {
                                var target = (ulong) (instruction.Address + instruction.Bytes.Length + mem.Displacement);
                                operands.Add(new LabelOperand(target, op.Size * 8, isMemory: true));
                                
                                break;
                            }

                            RegisterId? baseReg = null;
                            RegisterId? indexReg = null;
                            RegisterId? segmentReg = null;

                            if (mem.Base != null && mem.Base.Id != X86RegisterId.Invalid)
                                baseReg = MapRegister(mem.Base.Id);

                            if (mem.Index != null && mem.Index.Id != X86RegisterId.Invalid)
                                indexReg = MapRegister(mem.Index.Id);
                            
                            if (mem.Segment != null && mem.Segment.Id != X86RegisterId.Invalid)
                                segmentReg = MapRegister(mem.Segment.Id);

                            operands.Add(new MemoryOperand(
                                baseReg,
                                indexReg,
                                segmentReg,
                                mem.Scale,
                                mem.Displacement,
                                op.Size * 8
                            ));
                            break;
                        }
                        default: throw new InvalidEnumArgumentException();
                    }
                }
            }

            // if (mnemonic == "mov")
            // {
            //     operands.Insert(1, new MiddleCommentOperand("⟵–"));
            // }

            var instr = new Instruction(section, address, mnemonic, operands);
            instructions.Add(instr);
        }

        return instructions;
    }
    
    private static RegisterId MapRegister(X86RegisterId reg)
    {
        return reg switch
        {
            X86RegisterId.X86_REG_FS => RegisterId.FS,
            X86RegisterId.X86_REG_GS => RegisterId.GS,
            X86RegisterId.X86_REG_CS => RegisterId.CS,
            X86RegisterId.X86_REG_SS => RegisterId.SS,
            X86RegisterId.X86_REG_DS => RegisterId.DS,
            X86RegisterId.X86_REG_ES => RegisterId.ES,
            
            // RAX family
            X86RegisterId.X86_REG_RAX or
            X86RegisterId.X86_REG_EAX or
            X86RegisterId.X86_REG_AX  or
            X86RegisterId.X86_REG_AL  => RegisterId.RAX,

            // RBX
            X86RegisterId.X86_REG_RBX or
            X86RegisterId.X86_REG_EBX or
            X86RegisterId.X86_REG_BX  or
            X86RegisterId.X86_REG_BL  => RegisterId.RBX,

            // RCX
            X86RegisterId.X86_REG_RCX or
            X86RegisterId.X86_REG_ECX or
            X86RegisterId.X86_REG_CX  or
            X86RegisterId.X86_REG_CL  => RegisterId.RCX,

            // RDX
            X86RegisterId.X86_REG_RDX or
            X86RegisterId.X86_REG_EDX or
            X86RegisterId.X86_REG_DX  or
            X86RegisterId.X86_REG_DL  => RegisterId.RDX,

            // Stack
            X86RegisterId.X86_REG_RSP or
            X86RegisterId.X86_REG_ESP => RegisterId.RSP,

            X86RegisterId.X86_REG_RBP or
            X86RegisterId.X86_REG_EBP => RegisterId.RBP,

            X86RegisterId.X86_REG_RSI or
            X86RegisterId.X86_REG_ESI => RegisterId.RSI,

            X86RegisterId.X86_REG_RDI or
            X86RegisterId.X86_REG_EDI => RegisterId.RDI,

            // Extended
            X86RegisterId.X86_REG_R8  or X86RegisterId.X86_REG_R8D  => RegisterId.R8,
            X86RegisterId.X86_REG_R9  or X86RegisterId.X86_REG_R9D  => RegisterId.R9,
            X86RegisterId.X86_REG_R10 or X86RegisterId.X86_REG_R10D => RegisterId.R10,
            X86RegisterId.X86_REG_R11 or X86RegisterId.X86_REG_R11D => RegisterId.R11,
            X86RegisterId.X86_REG_R12 or X86RegisterId.X86_REG_R12D => RegisterId.R12,
            X86RegisterId.X86_REG_R13 or X86RegisterId.X86_REG_R13D => RegisterId.R13,
            X86RegisterId.X86_REG_R14 or X86RegisterId.X86_REG_R14D => RegisterId.R14,
            X86RegisterId.X86_REG_R15 or X86RegisterId.X86_REG_R15D => RegisterId.R15,
            
            X86RegisterId.X86_REG_RIP => RegisterId.RIP,

            _ => throw new NotImplementedException(reg.ToString())
        };
    }
}
