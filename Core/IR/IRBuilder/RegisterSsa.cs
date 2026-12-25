using System;
using System.Collections.Generic;
using System.Linq;

namespace RevZ.Core.IR.IRBuilder;

public abstract partial class IrBuilder
{
    private sealed class RegisterBlock(ulong address, ulong[] predecessors)
    {
        public ulong Address { get; } = address;
        public ulong[] Predecessors { get; } = predecessors;
        public Dictionary<Register, Value> Entry { get; } = [];
        public Dictionary<Register, Value>? Output { get; set; }
        public List<(Instruction, ulong)> Instructions { get; set; } = [];
        public BasicBlock? Block { get; set; }
        public Dictionary<Register, Phi> Phis { get; } = [];
    }

    private Dictionary<ulong, RegisterBlock>? _registerBlocks;
    private RegisterBlock? _currentRegisterBlock;
    private readonly Dictionary<Register, InitialRegisterValue> _initialRegisters = [];
    private readonly Dictionary<Value, Value> _resolvedRegisterValues = new(ReferenceEqualityComparer.Instance);

    protected Value ResolveRegisterValue(Value value)
    {
        var seen = new HashSet<Value>(ReferenceEqualityComparer.Instance);

        while (seen.Add(value) && _resolvedRegisterValues.TryGetValue(value, out var resolved))
            value = resolved;

        return value;
    }

    private readonly HashSet<(ulong, Register)> _readingRegisters = [];

    protected void ConfigureRegisterControlFlow(Dictionary<ulong, ulong[]> predecessors)
        => _registerBlocks = predecessors.ToDictionary(
            pair => pair.Key, pair => new RegisterBlock(pair.Key, pair.Value));

    private Value ReadEntryRegister(RegisterBlock block, Register register)
    {
        if (block.Entry.TryGetValue(register, out var existing))
            return existing;

        if (block.Predecessors.Length == 0)
        {
            if (!_initialRegisters.TryGetValue(register, out var initial))
                _initialRegisters[register] = initial = CreateInitialRegisterValue(register, new UnknownType(8));
            return block.Entry[register] = initial;
        }

        // Completed, single-predecessor edges can keep constants. Backedges and
        // unsealed joins need a phi before any instruction can fold their input.
        var key = (block.Address, register);
        if (block.Predecessors.Length == 1
            && _registerBlocks![block.Predecessors[0]].Output != null
            && _readingRegisters.Add(key))
        {
            var input = ReadExitRegister(_registerBlocks[block.Predecessors[0]], register);
            _readingRegisters.Remove(key);
            if (!block.Entry.ContainsKey(register))
                return block.Entry[register] = input;
            return block.Entry[register];
        }

        var result = CreateNamedValue($"phi_{register.Name}", new UnknownType(8));
        var phi = new Phi(result, [], []);
        block.Entry[register] = result;
        block.Phis[register] = phi;
        block.Instructions.Insert(0, (phi, block.Address));
        return result;
    }

    private Value ReadExitRegister(RegisterBlock block, Register register)
        => block.Output != null && block.Output.TryGetValue(register, out var value)
            ? value
            : ReadEntryRegister(block, register);

    protected void CompleteRegisterControlFlow()
    {
        if (_registerBlocks == null)
            return;

        var completed = new HashSet<Phi>(ReferenceEqualityComparer.Instance);
        while (true)
        {
            var pending = _registerBlocks.Values.SelectMany(block => block.Phis
                    .Where(pair => !completed.Contains(pair.Value))
                    .Select(pair => (Block: block, Register: pair.Key, Phi: pair.Value)))
                .ToArray();
            if (pending.Length == 0)
                break;

            foreach (var (block, register, phi) in pending)
            {
                var predecessors = block.Predecessors.Select(address => _registerBlocks[address])
                    .Where(predecessor => predecessor.Block != null).ToArray();
                var inputs = predecessors.Select(predecessor => ReadExitRegister(predecessor, register)).ToArray();
                var resolved = new Phi(phi.Result, predecessors.Select(predecessor => predecessor.Block!).ToArray(), inputs);
                var index = block.Instructions.FindIndex(pair => ReferenceEquals(pair.Item1, phi));
                block.Instructions[index] = (resolved, block.Address);
                block.Phis[register] = resolved;
                completed.Add(resolved);
            }
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var block in _registerBlocks.Values)
            foreach (var (register, phi) in block.Phis.ToArray())
            {
                var inputs = phi.Inputs.Where(input => !ReferenceEquals(input, phi.Result))
                    .Distinct<Value>(ReferenceEqualityComparer.Instance).ToArray();
                if (inputs.Length != 1)
                    continue;

                var replacement = inputs[0];
                _resolvedRegisterValues[phi.Result] = replacement;

                foreach (var user in phi.Result.UsedBy.ToArray())
                    user.UpdateOperand(phi.Result, replacement);
                foreach (var call in Blocks.SelectMany(candidate => candidate.Instructions)
                             .Select(pair => pair.Item1).OfType<Call>())
                    call.ReplaceCapturedRegister(phi.Result, replacement);
                foreach (var input in phi.Inputs)
                    input.UsedBy.Remove(phi);
                block.Instructions.RemoveAll(pair => ReferenceEquals(pair.Item1, phi));
                block.Phis.Remove(register);
                Values.Remove(phi.Result);
                changed = true;
            }
        }

        foreach (var block in _registerBlocks.Values.Where(block => block.Block != null))
            block.Block!.SetPredecessors(block.Predecessors.Select(address => _registerBlocks[address].Block)
                .OfType<BasicBlock>());
    }
}
