using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Disassembler.Core.Decompilation.Model;
using Disassembler.Core.Decompilation.Simulator;

namespace Disassembler.Core.Decompilation.Function;

public static class FunctionResolver
{
    private static readonly Dictionary<string, FunctionPrototype> Library = new()
    {
        ["printf"]  = new FunctionPrototype { Arguments = { DataType.String }, IsVariadic = true, ExtraArgsResolver = ctx => CountFormatSpecifiers(ctx, "rdi") },
        ["fprintf"] = new FunctionPrototype { Arguments = { DataType.FileStream, DataType.String }, IsVariadic = true, ExtraArgsResolver = ctx => CountFormatSpecifiers(ctx, "rsi") },
        ["sprintf"] = new FunctionPrototype { Arguments = { DataType.Pointer, DataType.String }, IsVariadic = true, ExtraArgsResolver = ctx => CountFormatSpecifiers(ctx, "rsi") },
        ["puts"]    = new FunctionPrototype { Arguments = { DataType.String } },
        ["gets"]    = new FunctionPrototype { Arguments = { DataType.Pointer } },
        ["fgets"]   = new FunctionPrototype { Arguments = { DataType.Pointer, DataType.Integer, DataType.FileStream } },
        ["strlen"]  = new FunctionPrototype { Arguments = { DataType.String } },
        ["strcmp"]  = new FunctionPrototype { Arguments = { DataType.String, DataType.String } },
        ["strncmp"] = new FunctionPrototype { Arguments = { DataType.String, DataType.String, DataType.Integer } },
        ["memset"]  = new FunctionPrototype { Arguments = { DataType.Pointer, DataType.Integer, DataType.Integer } },
        ["memcpy"]  = new FunctionPrototype { Arguments = { DataType.Pointer, DataType.Pointer, DataType.Integer } },
        ["malloc"]  = new FunctionPrototype { Arguments = { DataType.Integer } },
        ["free"]    = new FunctionPrototype { Arguments = { DataType.Pointer } },
        ["exit"]    = new FunctionPrototype { Arguments = { DataType.Integer } },
        ["__stack_chk_fail"] = new() { Arguments = { } }
    };
    
    private static int CountFormatSpecifiers(BlockContext ctx, string regName)
    {
        var val = ctx.GetRegister(regName);
        if (val.Type != SymbolicType.String || string.IsNullOrEmpty(val.Representation)) return 0;
        
        // find placeholders such as %d, %s, %p etc
        return Regex.Matches(val.Representation, @"(?<!%)%[^-1-9\s%.][^\s%]*").Count;
    }

    public static List<string> ResolveArguments(string funcName, BlockContext context)
    {
        string[] argRegs = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];
        
        if (!Library.TryGetValue(funcName, out var proto))
        {
            return GrabNonEmptyArgs(argRegs, context);
        }

        var args = new List<string>();
        var baseCount = proto.Arguments.Count;
        var extraCount = proto.ExtraArgsResolver?.Invoke(context) ?? 0;
        var totalToTake = Math.Min(baseCount + extraCount, argRegs.Length);

        for (var i = 0; i < totalToTake; i++)
        {
            args.Add(context.GetRegister(argRegs[i]).ToString());
        }

        return args;
    }

    private static List<string> GrabNonEmptyArgs(string[] regs, BlockContext ctx)
    {
        var args = new List<string>();
        foreach (var reg in regs)
        {
            var val = ctx.GetRegister(reg);
            if (val.Type == SymbolicType.Register) break; 
            args.Add(val.ToString());
        }
        return args;
    }

    public static string? ResolveFunctionName(Instruction instr, BlockContext context, DataResolver dataResolver)
    {
        return instr.Operands[0] switch
        {
            ImmediateOperand imm => imm.ReferenceName,
            LabelOperand lab => lab.ReferenceName,
            MemoryOperand mem => mem.ReferenceName,
            RegisterOperand reg => ResolveDynamicCall(reg, context, dataResolver),
            _ => null
        };
    }

    public static string ResolveDynamicCall(RegisterOperand reg, BlockContext context, DataResolver dataResolver)
    {
        var regVal = context.GetRegister(reg.Formatted);
        if (regVal.Type == SymbolicType.GlobalPointer || regVal.Type == SymbolicType.String)
            return regVal.Representation;
            
        return dataResolver.ResolveAddress(regVal.NumericValue).Representation;
    }
}