using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RevZ.Core.IR;

namespace RevZ.Core.Analysis;

/// <summary>Finds stack input regions and potentially unsafe string uses within a function.</summary>
public sealed partial class StackAnalyzer(Func<ulong, string?>? resolveString = null) : IFunctionAnalyzer
{
    public IEnumerable<AnalysisFinding> Analyze(AnalysisContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var values = new StackValueResolver(context.Function, resolveString);
        var events = context.Function.Blocks.ToDictionary(block => block, block => block.Instructions.Append(block.Terminator)
            .SelectMany(pair => Events(pair.Item1, pair.Item2)).ToArray());
        var reachable = Reachable(context.Function, cancellationToken);
        var canaries = reachable.SelectMany(block => events[block])
            .Where(item => item.Instruction is Store store && values.IsCanary(store.Data))
            .Select(item => values.StackOffset(((Store)item.Instruction).Address))
            .OfType<long>().ToArray();
        var reported = new HashSet<AnalysisFinding>();

        foreach (var block in reachable)
        {
            for (var index = 0; index < events[block].Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = events[block][index];

                if (item.Instruction is not Call call)
                    continue;

                foreach (var input in StackInputModels.GetInputs(call, values))
                {
                    var offset = values.StackOffset(input.Buffer);

                    if (offset is null || input.MaximumBytes is <= 0)
                        continue;

                    var location = $"IR stack base {offset.Value:+0;-0;0}";
                    yield return Finding("STACK001", $"{StackInputModels.Name(call)} writes input at {location}; "
                        + (input.MaximumBytes is { } size ? $"up to {size} bytes." : "size unknown."),
                        AnalysisSeverity.Info, item.Address, call);

                    if (input.Unbounded)
                        yield return Finding("STACK002", $"Input at {location} has no length limit; stack overflow is possible.",
                            AnalysisSeverity.Warning, item.Address, call);

                    if (input.MaximumBytes is { } count)
                    {
                        var boundary = canaries.Where(canary => canary >= offset.Value
                            && (decimal)canary - offset.Value < count).Select(canary => (long?)canary).Min();

                        if (boundary is not null)
                            yield return Finding("STACK003", $"The maximum input write at {location} can reach the stack canary.",
                                AnalysisSeverity.Warning, item.Address, call);
                    }

                    foreach (var finding in Trace(block, index + 1, input, offset.Value, item.Address))
                        if (reported.Add(finding))
                            yield return finding;
                }
            }
        }

        AnalysisFinding Finding(string rule, string message, AnalysisSeverity severity, ulong address, Call call)
            => new(rule, message, severity, context.Function.StartAddress, address) { Call = call };

        IEnumerable<AnalysisFinding> Trace(BasicBlock start, int startIndex, StackInput input, long offset, ulong source)
        {
            var work = new Stack<(BasicBlock Block, int Index, bool Terminated)>();
            var visited = new HashSet<(BasicBlock, int, bool)>();
            work.Push((start, startIndex, input.NullTerminated));

            while (work.TryPop(out var state))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!visited.Add(state))
                    continue;

                var terminated = state.Terminated;
                var killed = false;

                foreach (var item in events[state.Block].Skip(state.Index))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (item.Instruction is Store store && values.StackOffset(store.Address) == offset)
                    {
                        // A zero at the first byte makes subsequent string uses empty.
                        if (values.Constant(store.Data) == 0)
                        {
                            killed = true;
                            break;
                        }

                        terminated = false;
                    }

                    if (item.Instruction is not Call sink)
                        continue;

                    // A later input call can fail, retaining the previous contents.
                    if (StackInputModels.GetInputs(sink, values)
                        .Any(next => !next.NullTerminated && next.MaximumBytes is not <= 0
                            && values.StackOffset(next.Buffer) == offset))
                        terminated = false;

                    var name = StackInputModels.Name(sink);
                    var arguments = sink.Arguments;
                    var formatIndex = name switch
                    {
                        "printf" => 0,
                        "fprintf" or "__printf_chk" => 1,
                        "__fprintf_chk" => 2,
                        _ => -1
                    };

                    if (formatIndex >= 0 && arguments.Length > formatIndex)
                    {
                        if (values.StackOffset(arguments[formatIndex]) == offset)
                            yield return Finding("STACK004", $"Stack input from 0x{source:X} may be used as a format string.",
                                AnalysisSeverity.Warning, item.Address, sink);

                        if (!terminated && values.String(arguments[formatIndex]) is { } format)
                        {
                            foreach (var argument in UnboundedStringArguments(format, formatIndex + 1))
                                if (argument < arguments.Length && values.StackOffset(arguments[argument]) == offset)
                                    yield return Unterminated(item.Address, sink);
                        }
                    }
                    else if (!terminated && name is "puts" or "strlen" && arguments.Length > 0
                        && values.StackOffset(arguments[0]) == offset)
                    {
                        yield return Unterminated(item.Address, sink);
                    }
                }

                if (!killed)
                    foreach (var successor in Successors(state.Block))
                        work.Push((successor, 0, terminated));
            }

            AnalysisFinding Unterminated(ulong address, Call sink) => Finding("STACK005",
                $"Stack input from 0x{source:X} may be read as a string without a NUL terminator.",
                AnalysisSeverity.Warning, address, sink);
        }
    }

    private static IEnumerable<int> UnboundedStringArguments(string format, int argument)
    {
        for (var index = 0; index < format.Length; index++)
        {
            if (format[index] != '%' || ++index >= format.Length || format[index] == '%')
                continue;

            while (index < format.Length && "-+ #0'".Contains(format[index]))
                index++;

            if (index < format.Length && format[index] == '*')
            {
                argument++;
                index++;
            }

            while (index < format.Length && char.IsAsciiDigit(format[index]))
                index++;

            if (index >= format.Length || format[index] == '$')
                yield break;

            var bounded = format[index] == '.';

            if (bounded)
            {
                index++;

                // A dynamic precision can be negative, meaning no bound.
                if (index < format.Length && format[index] == '*')
                {
                    bounded = false;
                    argument++;
                    index++;
                }

                while (index < format.Length && char.IsAsciiDigit(format[index]))
                    index++;
            }

            var lengthStart = index;

            while (index < format.Length && "hljztL".Contains(format[index]))
                index++;

            if (index >= format.Length || !"diouxXaAeEfFgGcspn".Contains(format[index]))
                yield break;

            if (format[index] == 's' && index == lengthStart && !bounded)
                yield return argument;

            argument++;
        }
    }

    private static IEnumerable<(Instruction Instruction, ulong Address)> Events(Instruction instruction, ulong address)
    {
        foreach (var operand in instruction.Operands)
        {
            if (operand is not InlineCallValue inline)
                continue;

            foreach (var item in Events(inline.Call, address))
                yield return item;
        }

        yield return (instruction, address);
    }

    private static IEnumerable<BasicBlock> Successors(BasicBlock block)
    {
        switch (block.Terminator.Item1)
        {
            case Branch { BlockTarget: { } target }:
                yield return target;
                break;
            case CBranch branch:
                if (branch.TrueTarget is { } left)
                    yield return left;

                if (branch.FalseTarget is { } right)
                    yield return right;

                break;
        }
    }

    private static HashSet<BasicBlock> Reachable(Function function, CancellationToken cancellationToken)
    {
        var visited = new HashSet<BasicBlock>();
        var work = new Stack<BasicBlock>(function.Blocks.Take(1));

        while (work.TryPop(out var block))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!visited.Add(block))
                continue;

            foreach (var successor in Successors(block))
                work.Push(successor);
        }

        return visited;
    }
}
