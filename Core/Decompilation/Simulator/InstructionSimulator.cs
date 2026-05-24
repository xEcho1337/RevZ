﻿using System;
using System.Collections.Generic;
using Revbro.Core.Decompilation.Function;
using Revbro.Core.Decompilation.Model;
using Revbro.Data;

namespace Revbro.Core.Decompilation.Simulator;

public class InstructionSimulator(BlockContext context, DataResolver dataResolver, CodeWriter writer)
{
    public void Simulate(Instruction instr)
    {
        switch (instr.Mnemonic)
        {
            // common operations.
            case "mov": case "movzx":
                HandleMov(instr); break;
            case "lea":  HandleLea(instr); break;
            case "add": case "sub": 
                HandleArithmetic(instr); break;
            case "xor": HandleXor(instr); break;
            case "call": HandleCall(instr); break;
            case "ret": writer.WriteLine("return;"); break;
            case "cmp": HandleCmp(instr); break;
            case "test": HandleTest(instr); break;
            case "jmp": HandleJmp(instr); break;
            case "je": case "jz": case "jne": case "jnz":
            case "jg": case "jl": case "jge": case "jle":
            case "jbe": case "jna":
                HandleJcc(instr); break;

            case "int":
                if (instr.Operands[0] is not ImmediateOperand { Value: 0x80 })
                    break;
                goto case "syscall";
            case "sysenter": case "syscall": HandleSyscall(); break;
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
            case RegisterOperand regDest when src is MemoryOperand mem:
                // examples:
                // mov  eax, [rbp + rax - 0x210]
                // mov  eax, [rbp - 0x210]
                var val = context.ReadMemory(dataResolver, mem, instr.Address, instr.Length);
                context.SetRegister(regDest.Formatted, val);
                break;
            case MemoryOperand memDest:
                var assignedValue = TryResolveAssignedValue(src);
                if (assignedValue == null) break;

                context.WriteMemory(memDest, assignedValue);
                
                var slot = context.GetOrCreateStackSlot(memDest.Displacement, memDest.Size);
                var target = context.GetStackValue(memDest.Displacement, memDest.Size);
                
                slot.Write(slot.ValueSymbol(), memDest.Size);
                
                var symbolic = context.ReadMemory(dataResolver, memDest, instr.Address, instr.Length);
                
                switch (src)
                {
                    case ImmediateOperand:
                        writer.WriteLine($"{symbolic} = {src.Formatted};");
                        break;
                    case RegisterOperand:
                        writer.WriteLine($"{memDest.SizeAsCode} {target} = {assignedValue};");
                        break;
                }
                
                break;
        }
    }

    private void HandleLea(Instruction instr)
    {
        if (instr.Operands[0] is not RegisterOperand dst) return;
    
        var op1 = instr.Operands[1];
        SymbolicValue resolved;

        switch (op1)
        {
            case MemoryOperand mem:
                Console.WriteLine("Instr: " + instr);
                
                switch (mem.Base)
                {
                    case RegisterId.RIP:
                        ulong targetAddr = instr.Address + (ulong)instr.Length + (ulong)mem.Displacement;
                        resolved = dataResolver.ResolveAddress(targetAddr);
                        break;
                    case null:
                        resolved = dataResolver.ResolveAddress((ulong) mem.Displacement);
                        break;
                    case RegisterId.RBP:
                        context.SetRegister(dst.Formatted, context.GetStackAddress(mem.Displacement, mem.Size));
                        return;
                    default:
                        if (mem.Base == null) return;
                        resolved = context.GetRegister(mem.Base!.ToString().ToLower());
                        // TODO properly
                        Console.WriteLine("Base: " + mem.Base);
                        break;
                }

                break;
            case LabelOperand label:
                resolved = dataResolver.ResolveAddress(label.Address);
                break;
            default:
                return;
        }

        context.SetRegister(dst.Formatted, resolved);
    }

    private void HandleArithmetic(Instruction instr)
    {
        var first = instr.Operands[0];
        var src = instr.Operands[1];
                
        var isAdd = instr.Mnemonic == "add";
        var oper = isAdd ? "+" : "-";
        ulong numeric = 0;

        switch (first)
        {
            case RegisterOperand regDst:
                var old = context.GetRegister(regDst.Formatted);
                
                switch (src)
                {
                    case ImmediateOperand immSrc:
                        context.SetRegister(regDst.Formatted, new SymbolicValue {
                            Type = old.Type,
                            NumericValue = isAdd ? old.NumericValue + (ulong)immSrc.Value : old.NumericValue - (ulong)immSrc.Value,
                            Representation = $"({old.Representation} {oper} {immSrc.Value})"
                        });
                        break;

                    case RegisterOperand regSrc:
                        var register = context.GetRegister(regSrc.Formatted);
                        if (old.Type == SymbolicType.Constant && register.Type == SymbolicType.Constant)
                            numeric = isAdd ? old.NumericValue + register.NumericValue : old.NumericValue - register.NumericValue;

                        context.SetRegister(regDst.Formatted, new SymbolicValue {
                            Type = old.Type,
                            NumericValue = numeric,
                            Representation = $"({old.Representation} {(isAdd ? "+" : "-")} {register.Representation})"
                        });

                        // If arithmetic is used to set flags (e.g., sub reg, imm/mem followed by je), record comparison
                        if (!isAdd)
                            context.SetComparison(old.Representation, register.Representation, "cmp");

                        break;

                    case MemoryOperand memSrc:
                        var right = context.ReadMemory(dataResolver, memSrc, instr.Address, instr.Length);

                        if (old.Type == SymbolicType.Constant && right.Type == SymbolicType.Constant)
                            numeric = isAdd ? old.NumericValue + right.NumericValue : old.NumericValue - right.NumericValue;

                        context.SetRegister(regDst.Formatted, new SymbolicValue {
                            Type = old.Type,
                            NumericValue = numeric,
                            Representation = $"({old.Representation} {(isAdd ? "+" : "-")} {right.Representation})"
                        });

                        // record comparison so a following conditional jump (je/jne/etc.) uses this subtraction
                        context.SetComparison(old.Representation, right.Representation, "cmp");
                        break;

                    default:
                        return;
                }
                
                break;
            case MemoryOperand memDst:
                var memory = context.ReadMemory(dataResolver, memDst, instr.Address, instr.Length);
                var repr = memory.Representation;
                
                switch (src)
                {
                    case ImmediateOperand imm:
                        var right = imm.Value == 1 ? $"{oper}{oper}" : $" {oper}= {imm.Value}";
                        repr += right;
                        
                        context.WriteMemory(memDst, new SymbolicValue {
                            Type = memory.Type,
                            NumericValue = isAdd ? memory.NumericValue + (ulong)imm.Value : memory.NumericValue - (ulong)imm.Value,
                            Representation = repr
                        });
                        writer.WriteLine(repr);
                        
                        break;
                    case RegisterOperand reg:
                        var srcReg = context.GetRegister(reg.Formatted);
                       repr += $" {oper}= {srcReg.Representation}";
                        
                        context.WriteMemory(memDst, new SymbolicValue {
                            Type = memory.Type,
                            NumericValue = isAdd
                                ? memory.NumericValue + srcReg.NumericValue 
                                : memory.NumericValue - srcReg.NumericValue,
                            Representation = repr
                        });
                        writer.WriteLine(repr);
                        break;
                }
                
                break;
            default:
                break;
        }
        if (first is not RegisterOperand dst) return;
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

        var (retType, args) = FunctionResolver.ResolveArguments(funcName, context);
        var callExpr = BuildCallExpression(funcName, args);
        var hasReturnValue = HasReturnValue(retType);

        if (hasReturnValue)
        {
            context.SetRegister("rax", new SymbolicValue(callExpr));
        }

        // After any call, caller-saved registers become undefined. Clear them so subsequent
        // argument/resolution logic doesn't reuse stale values (prevents e.g. reusing
        // previous printf args as arguments to __stack_chk_fail).
        foreach (var reg in new[] { "rdi", "rsi", "rdx", "rcx", "r8", "r9", "r10", "r11" })
        {
            context.SetRegister(reg, new SymbolicValue(reg));
        }

        if (!hasReturnValue || ReturnsValueAndHasMeaningfulSideEffects(funcName))
        {
            writer.WriteLine($"{callExpr};");
        }
    }

    private static bool ReturnsValueAndHasMeaningfulSideEffects(string funcName)
    {
        return funcName is "printf" or "fprintf" or "sprintf" or "snprintf" or "puts" or "fgets" or "memset";
    }
    
    private void HandleJcc(Instruction instr)
    {
        var condition = GetConditionOperator(instr.Mnemonic);
        var target = GetJumpTarget(instr);

        var ifText = $"if ({context.LastComparisonLhs} {condition} {context.LastComparisonRhs}) goto LABEL_{target:X};";
        writer.WriteLine(ifText);
    }

    private void HandleJmp(Instruction instr)
    {
        var target = GetJumpTarget(instr);
        writer.WriteLine($"goto LABEL_{target:X};");
    }
    
    private void HandleCmp(Instruction instr)
    {
        var leftOperand = instr.Operands[0];
        var rightOperand = instr.Operands[1];
        var left = ResolveOperandValue(leftOperand, instr);
        var right = ResolveOperandValue(rightOperand, instr);

        context.SetComparison(left, right, "cmp");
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
        context.SetComparison(op, "0", "test");
    }

    private void HandleSyscall()
    {
        var rax = context.GetRegister("rax").NumericValue;
        var syscall = rax > (ulong)SyscallTable.syscalls.Length ? null : SyscallTable.syscalls[rax];

        if (syscall == null)
        {
            writer.WriteLine($"__syscall({rax}, ...); // unknown");
        }
        else
        {
            writer.Write($"__{syscall.Name}(");

            string[] argRegs = ["rdi", "rsi", "rdx", "rcx", "r10", "r8", "r9"];
            for (byte i = 0; i < syscall.NumberOfParams; i++)
            {
                var reg = context.GetRegister(argRegs[i]);
                writer.WriteRaw($"{reg.NumericValue}{(i < (syscall.NumberOfParams - 1) ? ", " : "")}");
            }

            writer.WriteRaw($"{(syscall.Deprecated ? "...); // DEPRECATED" : ");")}\n");
        }
    }

    private SymbolicValue? TryResolveAssignedValue(IOperand operand) => operand switch 
    {
        RegisterOperand register => context.GetRegister(register.Formatted),
        ImmediateOperand immediate => SymbolicValue.Constant((ulong)immediate.Value),
        _ => null
    };

    private static string BuildCallExpression(string funcName, List<string> args)
    {
        return $"{funcName}({string.Join(", ", args)})";
    }

    private static bool HasReturnValue(string retType)
    {
        return !string.IsNullOrWhiteSpace(retType) &&
               !string.Equals(retType, "void", StringComparison.Ordinal);
    }

    private static string GetConditionOperator(string mnemonic)
    {
        return mnemonic switch
        {
            "je" or "jz"   => "==",
            "jne" or "jnz" => "!=",

            // signed
            "jg"  => ">",
            "jl"  => "<",
            "jge" => ">=",
            "jle" => "<=",

            // unsigned
            "ja"  => "> (unsigned)",
            "jb"  => "< (unsigned)",
            "jae" => ">= (unsigned)",
            "jbe" or "jna" => "<= (unsigned)",

            _ => "?"
        };
    }
    
    private static ulong GetJumpTarget(Instruction instr)
    {
        return instr.Operands[0] switch
        {
            LabelOperand label => label.Address,
            ImmediateOperand imm => (ulong)imm.Value,
            _ => 0u
        };
    }
}
