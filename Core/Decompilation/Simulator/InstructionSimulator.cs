using System;
using System.Collections.Generic;
using Revbrrr.Core.Decompilation.Function;
using Revbrrr.Core.Decompilation.Model;

namespace Revbrrr.Core.Decompilation.Simulator;

public class InstructionSimulator(BlockContext context, DataResolver dataResolver, CodeWriter writer)
{
    public void Simulate(Instruction instr)
    {
        switch (instr.Mnemonic)
        {
            // common operations
            case "mov":  HandleMov(instr); break;
            case "lea":  HandleLea(instr); break;
            case "add":  
            case "sub":  HandleArithmetic(instr); break;
            case "xor":  HandleXor(instr); break;
            case "call": HandleCall(instr); break;
            case "ret":  writer.WriteLine("return;"); break;
            case "cmp": HandleCmp(instr); break;
            case "test": HandleTest(instr); break;
            case "jmp": HandleJmp(instr); break;
            case "je": case "jz": case "jne": case "jnz":
            case "jg": case "jl": case "jge": case "jle":
                HandleJcc(instr); break;
        }
    }

    private void HandleMov(Instruction instr)
    {
        var dest = instr.Operands[0];
        var src = instr.Operands[1];

        switch (dest)
        {
            case RegisterOperand regDest when src is ImmediateOperand imm:
                context.SetRegister(regDest.Formatted, SymbolicValue.Constant((ulong)imm.Value));
                break;
            case RegisterOperand regDest when src is RegisterOperand regSrc:
                context.SetRegister(regDest.Formatted, context.GetRegister(regSrc.Formatted));
                break;
            case RegisterOperand regDest when src is LabelOperand labSrc:
                var valueFromMemory = dataResolver.ReadValueAt(labSrc.Address, regDest.Size / 8);
                context.SetRegister(regDest.Formatted, valueFromMemory);
                break;
            case RegisterOperand regDest:
            {
                if (src is MemoryOperand mem)
                {
                    var val = context.ReadMemory(dataResolver, mem, instr.Address, instr.Length);
                    context.SetRegister(regDest.Formatted, val);
                }
                break;
            }
            case MemoryOperand memDest:
            {
                // Store to stack/memory
                var val = src switch
                {
                    RegisterOperand rs => context.GetRegister(rs.Formatted),
                    ImmediateOperand i => SymbolicValue.Constant((ulong)i.Value),
                    _ => null
                };
                
                if (val == null) break;
                Console.WriteLine("Moving " + val + " into " + memDest);
                Console.WriteLine("Val Type: " + val.Type);
                Console.WriteLine("Val Representation: " + val.Representation);
                context.WriteMemory(memDest, val);
                break;
            }
        }
    }

    private void HandleLea(Instruction instr)
    {
        if (instr.Operands[0] is not RegisterOperand reg) return;
    
        var op1 = instr.Operands[1];
        ulong targetAddr;

        switch (op1)
        {
            case MemoryOperand mem:
                switch (mem.Base)
                {
                    case RegisterId.RIP:
                        targetAddr = instr.Address + (ulong)instr.Length + (ulong)mem.Displacement;
                        break;
                    case null:
                        targetAddr = (ulong)mem.Displacement;
                        break;
                    case RegisterId.RBP:
                        context.SetRegister(reg.Formatted, SymbolicValue.StackVar(mem.Displacement));
                        return;
                    default:
                        return;
                }

                break;
            case LabelOperand label:
                targetAddr = label.Address;
                break;
            default:
                return;
        }

        var resolved = dataResolver.ResolveAddress(targetAddr);
        context.SetRegister(reg.Formatted, resolved);
    }

    private void HandleArithmetic(Instruction instr)
    {
        if (instr.Operands[0] is not RegisterOperand reg || instr.Operands[1] is not ImmediateOperand imm) return;
        
        var old = context.GetRegister(reg.Formatted);
        var isAdd = instr.Mnemonic == "add";
            
        context.SetRegister(reg.Formatted, new SymbolicValue {
            Type = old.Type,
            NumericValue = isAdd ? old.NumericValue + (ulong)imm.Value : old.NumericValue - (ulong)imm.Value,
            Representation = $"({old.Representation} {(isAdd ? "+" : "-")} {imm.Value})"
        });
    }

    private void HandleXor(Instruction instr)
    {
        var d = instr.Operands[0] as RegisterOperand;
        var s = instr.Operands[1] as RegisterOperand;
        
        if (d?.Formatted == s?.Formatted) // xor eax, eax -> eax = 0
            context.SetRegister(d!.Formatted, SymbolicValue.Constant(0));
    }
    
    private void HandleCall(Instruction instr)
    {
        var funcName = FunctionResolver.ResolveFunctionName(instr, context, dataResolver);

        if (funcName == null)
        {
            Console.WriteLine($"Ignoring function call at {instr.Address:X8}");
            return;
        }

        var args = FunctionResolver.ResolveArguments(funcName, context);
        writer.WriteLine($"{funcName}({string.Join(", ", args)});");
        
        context.SetRegister("rax", new SymbolicValue($"{funcName}_result") 
        { 
            Type = SymbolicType.GlobalPointer
        });
    }
    
    private void HandleJcc(Instruction instr)
    {
        var condition = instr.Mnemonic switch
        {
            "je" or "jz"   => "==",
            "jne" or "jnz" => "!=",
            "jg"           => ">",
            "jl"           => "<",
            "jge"          => ">=",
            "jle"          => "<=",
            _              => "?"
        };

        var target = instr.Operands[0] switch
        {
            LabelOperand label => label.Address,
            ImmediateOperand imm => (ulong) imm.Value,
            _ => 0u
        };

        var ifText = $"if ({context.LastComparisonLhs} {condition} {context.LastComparisonRhs}) goto LABEL_{target:X};";
        writer.WriteLine(ifText);
    }

    private void HandleJmp(Instruction instr)
    {
        var target = instr.Operands[0] switch
        {
            LabelOperand label => label.Address,
            ImmediateOperand imm => (ulong) imm.Value,
            _ => 0u
        };
        writer.WriteLine($"goto LABEL_{target:X};");
    }
    
    private void HandleCmp(Instruction instr)
    {
        var leftOperand = instr.Operands[0];
        var rightOperand = instr.Operands[1];
        var left = ResolveOperandValue(leftOperand, instr);
        var right = ResolveOperandValue(rightOperand, instr);

        Console.WriteLine($"Left Operand: {leftOperand} -> {left} | Right Operand: {rightOperand} -> {right}");

        context.LastComparisonLhs = left;
        context.LastComparisonRhs = right;
        context.LastComparisonOp = "cmp";
    }

    private string ResolveOperandValue(IOperand operand, Instruction instr)
    {
        return operand switch
        {
            ImmediateOperand imm => imm.Value.ToString(),
            RegisterOperand reg => context.GetRegister(reg.Formatted).ToString(),
            MemoryOperand mem => context.ReadMemory(dataResolver, mem, instr.Address, instr.Length).ToString(),
            LabelOperand label => label.Address.ToString(),
            _ => operand.Formatted
        };
    }

    private void HandleTest(Instruction instr)
    {
        var op = context.GetRegister(instr.Operands[0].Formatted).Representation;
        context.LastComparisonLhs = op;
        context.LastComparisonRhs = "0";
        context.LastComparisonOp = "test";
    }
}
