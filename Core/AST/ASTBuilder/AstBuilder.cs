using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RevZ.Core.AST.ASTBuilder.Steps;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder;

public class AstBuilder(Module mod, Func<ulong, string?>? resolveString = null, SymbolTable? rootSymbols = null)
{
    private readonly SymbolTable _rootSyms = rootSymbols ?? new(null);
    private readonly List<Node> _rootNodes = [];

    internal Func<Call, ImmutableArray<string>>? GetCallComments { get; init; }

    private FunctionNode BuildFunc(Function func)
    {
        SymbolTable syms = new(_rootSyms);
        for (var index = 0; index < func.Parameters.Length; index++)
        {
            var param = func.Parameters[index];
            var symbol = new Symbol(SymbolKind.FunctionParam, param.Item2, param.Item1);
            syms.Add(symbol);

            if (func.CallConv is { } callConv && index < callConv.Arguments.Length)
                syms.AddAlias(callConv.Arguments[index].Name, symbol);
        }

        var controlFlow = new AstControlFlowAnalysis(func);
        var body = new AstFunctionEmitter(controlFlow, resolveString, GetCallComments).Build(syms, func);
        var context = new AstFunctionContext(
            func,
            syms,
            body);

        AstPipeline.Run(context, [
            new StructureControlFlowStep(),
            new CollapseConsecutiveLabelsStep(),
            new InlineUniqueGotoTargetsStep(),
            new InlineTerminalLabelsStep(),
            new RemoveUnreferencedLabelsStep(),
            new StructureControlFlowStep(),
            new RemoveUnreferencedLabelsStep(),
            new HoistEscapingDeclarationsStep(),
            new InlineAddressAliasesStep(),
            new RemoveDeadPhiAssignmentsStep(),
            new RemoveRedundantTerminalBlockStep(),
            new ConditionSimplificationStep(),
        ]);

        return new FunctionNode(
            _rootSyms.Get(func.Name)!,
            func.Parameters,
            func.CallConv!,
            context.Body
        );
    }

    public Ast Build(IEnumerable<Function>? selectedFunctions = null)
    {
        var timer = Stopwatch.StartNew();
        Console.WriteLine($"[AST] Building symbols for {mod.Functions.Count} functions...");
        foreach (var func in mod.Functions)
            if (_rootSyms.Get(func.Name) is null)
                _rootSyms.Add(new Symbol(SymbolKind.Function, func.Name, func.Type));

        var functions = (selectedFunctions ?? mod.Functions)
            .Where(func => !func.IsExternal)
            .ToArray();
        var rootNodes = new FunctionNode[functions.Length];
        var completed = 0;

        Parallel.For(
            0,
            functions.Length,
            index =>
            {
                var functionTimer = index >= functions.Length - 10
                    ? Stopwatch.StartNew()
                    : null;
                rootNodes[index] = BuildFunc(functions[index]);

                if (functionTimer != null)
                    Console.WriteLine($"[AST] Function {index + 1}/{functions.Length} '{functions[index].Name}' completed in {functionTimer.Elapsed.TotalSeconds:F3}s");

                var count = Interlocked.Increment(ref completed);

                if (count % 1000 == 0 || count == functions.Length)
                    Console.WriteLine($"[AST] Functions: {count}/{functions.Length} ({timer.Elapsed.TotalSeconds:F1}s)");
            });
        _rootNodes.AddRange(rootNodes);
        Console.WriteLine($"[AST] Built {functions.Length} functions in {timer.Elapsed.TotalSeconds:F3}s");

        return new Ast(_rootSyms)
        {
            RootNodes = _rootNodes
        };
    }
}
