using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using RevZ.Core.IR;

namespace RevZ.Core.AST.ASTBuilder.Steps;

internal sealed partial class AstFunctionEmitter
{
    private bool TryEmitStructuredFunction(SymbolTable symbols, Function function, List<Node> nodes)
    {
        if (function.Blocks.Count == 0)
            return true;

        var emitted = new HashSet<BasicBlock>();
        var path = new HashSet<BasicBlock>();
        var previousInlinedExits = _inlinedLoopExits.ToHashSet();
        var budget = 4096;

        bool Emit(BasicBlock block, List<Node> output, BasicBlock? stop = null)
        {
            if (ReferenceEquals(block, stop))
                return true;

            if (--budget < 0 || path.Contains(block))
                return false;

            // A shared bare return can be repeated without duplicating an epilogue.
            if (!emitted.Add(block))
            {
                if (block.Instructions.Count != 0 || block.Terminator.Item1 is not (Return or Unreachable))
                    return false;

                output.Add(Translate(symbols, block.Terminator.Item1));
                return true;
            }

            path.Add(block);
            var success = false;

            if (controlFlow.TryGetLoop(block, out var layout))
            {
                var loopBlocks = new HashSet<BasicBlock>();
                success = TryEmitNaturalLoop(symbols, function, layout, out var loop, out var continuation, loopBlocks,
                        structureFunction: true)
                    && !loopBlocks.Any(candidate => !ReferenceEquals(candidate, block) && emitted.Contains(candidate)
                        && (candidate.Instructions.Count != 0 || candidate.Terminator.Item1 is not (Return or Unreachable)));

                if (success)
                {
                    emitted.UnionWith(loopBlocks);
                    output.Add(loop);
                    success = continuation == null || Emit(continuation, output, stop);
                }
            }
            else
            {
                AddTranslatedInstructions(output, symbols, block.Instructions);

                switch (block.Terminator.Item1)
                {
                    case Branch { BlockTarget: { } target }:
                        success = Emit(target, output, stop);
                        break;
                    case CBranch { TrueTarget: { } trueTarget, FalseTarget: { } falseTarget } branch:
                        var join = controlFlow.FindJoin(trueTarget, falseTarget, null, stop, path) ?? stop;
                        var trueNodes = new List<Node>();
                        var falseNodes = new List<Node>();
                        success = Emit(trueTarget, trueNodes, join) && Emit(falseTarget, falseNodes, join);

                        if (success)
                        {
                            Node condition = Translate(symbols, branch.Cmp);

                            if (trueNodes.Count == 0)
                            {
                                condition = new LogicalNotNode(condition);
                                (trueNodes, falseNodes) = (falseNodes, trueNodes);
                            }

                            output.Add(new IfStmtNode(condition,
                                new BlockNode(symbols, trueNodes.ToImmutableArray()),
                                falseNodes.Count == 0 ? null : new BlockNode(symbols, falseNodes.ToImmutableArray())));
                            success = join == null || ReferenceEquals(join, stop) || Emit(join, output, stop);
                        }

                        break;
                    case Return or Unreachable:
                        output.Add(Translate(symbols, block.Terminator.Item1));
                        success = true;
                        break;
                }
            }

            path.Remove(block);
            return success;
        }

        if (Emit(function.Blocks[0], nodes))
            return true;

        _inlinedLoopExits.IntersectWith(previousInlinedExits);
        return false;
    }
}
