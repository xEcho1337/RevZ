using RevZ.Core.AST;
using RevZ.Core.IR;

namespace RevZ.RegressionTests;

// Executes the observable calls, memory accesses, branches and return value of test ASTs.
internal sealed class AstExecution
{
    private readonly List<Action> _code = [];
    private readonly Dictionary<string, int> _labels = [];
    private readonly Dictionary<string, long> _variables = [];
    private readonly Dictionary<long, long> _memory = [];
    private readonly Stack<string> _loopExits = [];
    private readonly Stack<int> _loopStarts = [];
    private readonly long _validationResult;
    private readonly string? _noReturn;
    private readonly long _syscallResult;
    private readonly int? _callLimit;
    private readonly IReadOnlyDictionary<string, long>? _callResults;
    private int _pc;
    public List<string> Calls { get; } = [];
    public List<long> ValidationArguments { get; } = [];
    public List<long[]> Syscalls { get; } = [];
    public long? ReturnValue { get; private set; }
    public IReadOnlyDictionary<long, long> Memory => _memory;

    public AstExecution(BlockNode body, long argc = 2, long validationResult = 0, string? noReturn = null,
        IReadOnlyDictionary<long, long>? memory = null, long syscallResult = 0, int? callLimit = null,
        IReadOnlyDictionary<string, long>? parameters = null, IReadOnlyDictionary<string, long>? callResults = null)
    {
        _validationResult = validationResult;
        _noReturn = noReturn;
        _syscallResult = syscallResult;
        _callLimit = callLimit;
        _callResults = callResults;
        _variables["param0"] = argc;
        _variables["param1"] = 0x8000;
        _variables["condition"] = argc;

        if (parameters != null)
            foreach (var (name, value) in parameters)
                _variables[name] = value;

        _memory[0x8008] = 0x9000;
        if (memory != null)
            foreach (var (address, value) in memory)
                _memory[address] = value;
        Emit(body);
        var steps = 0;
        while (_pc < _code.Count)
        {
            if (++steps > 10000) throw new InvalidOperationException("Test AST did not terminate.");
            _code[_pc++]();
        }
    }

    private void Emit(Node node)
    {
        switch (node)
        {
            case BlockNode block:
                foreach (var child in block.Nodes) Emit(child);
                break;
            case LabelNode label:
                _labels.Add(label.Symbol.Name, _code.Count);
                break;
            case IdentifierNode { Symbol.Kind: SymbolKind.Label } label:
                Jump(label.Symbol.Name);
                break;
            case GotoNode { Node: IdentifierNode label }:
                Jump(label.Symbol.Name);
                break;
            case GotoNode:
                _code.Add(() => throw new NotSupportedException("Test execution reached an indirect jump."));
                break;
            case IfStmtNode branch:
                var falseIndex = 0;
                _code.Add(() => { if (Evaluate(branch.Condition) == 0) _pc = falseIndex; });
                Emit(branch.True);
                var end = 0;
                _code.Add(() => _pc = end);
                falseIndex = _code.Count;
                if (branch.False is not null) Emit(branch.False);
                end = _code.Count;
                break;
            case WhileStmtNode loop:
                var start = _code.Count;
                var exit = $"test_loop_exit_{start}";
                _loopExits.Push(exit);
                _loopStarts.Push(start);
                if (loop.Condition is not null)
                    _code.Add(() => { if (Evaluate(loop.Condition) == 0) _pc = _labels[exit]; });
                Emit(loop.Body);
                _code.Add(() => _pc = start);
                _labels[exit] = _code.Count;
                _loopExits.Pop();
                _loopStarts.Pop();
                break;
            case ContinueStmtNode:
                var loopStart = _loopStarts.Peek();
                _code.Add(() => _pc = loopStart);
                break;
            case BreakStmtNode:
                Jump(_loopExits.Peek());
                break;
            case ReturnNode result:
                _code.Add(() => { ReturnValue = result.Value is null ? null : Evaluate(result.Value); _pc = _code.Count; });
                break;
            case UnreachableNode:
                _code.Add(() => _pc = _code.Count);
                break;
            case VarDeclNode declaration:
                _code.Add(() => Assign(declaration.Symbol, Evaluate(declaration.Value)));
                break;
            case AssignNode assignment:
                _code.Add(() => Assign(assignment.Lhs, Evaluate(assignment.Rhs)));
                break;
            case CallFunctionNode call:
                _code.Add(() => Evaluate(call));
                break;
            default:
                throw new NotSupportedException($"Test AST statement: {node.GetType().Name}");
        }
    }

    private void Jump(string target) => _code.Add(() => _pc = _labels[target]);

    private void Assign(Node node, long value)
    {
        switch (node)
        {
            case IdentifierNode identifier: Assign(identifier.Symbol, value); break;
            case StackSlotNode slot: _memory[Evaluate(slot.Address)] = value; break;
            case MemAddressNode memory: _memory[Evaluate(memory.Value)] = value; break;
            default: throw new NotSupportedException($"Test AST assignment: {node.GetType().Name}");
        }
    }

    private void Assign(Symbol symbol, long value)
        => _variables[symbol.Name] = symbol.Type is IntType ? ConvertInteger(value, symbol.Type) : value;

    private long Evaluate(Node node)
    {
        switch (node)
        {
            case NumberLiteral number: return number.Number;
            case CharLiteral character: return character.Char;
            case BooleanLiteral boolean: return boolean.Boolean ? 1 : 0;
            case ConditionalExpressionNode conditional:
                return Evaluate(Evaluate(conditional.Condition) != 0 ? conditional.True : conditional.False);
            case CastNode cast:
                return ConvertInteger(Evaluate(cast.Value), cast.Type);
            case IdentifierNode identifier:
                if (_variables.TryGetValue(identifier.Symbol.Name, out var value)) return value;
                if (StackSlotNode.IsAddress(identifier)) return 0x100000;
                throw new InvalidOperationException($"Undefined variable: {identifier.Symbol.Name}");
            case StackSlotNode slot: return _memory[Evaluate(slot.Address)];
            case MemAddressNode memory: return _memory[Evaluate(memory.Value)];
            case LogicalNotNode logical: return Evaluate(logical.Value) == 0 ? 1 : 0;
            case BinaryOperationNode binary:
                var lhs = Evaluate(binary.Lhs);
                var rhs = Evaluate(binary.Rhs);
                return binary.Op switch
                {
                    BinaryOperation.Operator.Add => unchecked(lhs + rhs),
                    BinaryOperation.Operator.Sub => unchecked(lhs - rhs),
                    BinaryOperation.Operator.And => lhs & rhs,
                    BinaryOperation.Operator.Or => lhs | rhs,
                    BinaryOperation.Operator.Xor => lhs ^ rhs,
                    BinaryOperation.Operator.Mul => unchecked(lhs * rhs),
                    BinaryOperation.Operator.LShift => lhs << (int)rhs,
                    BinaryOperation.Operator.RShift => lhs >> (int)rhs,
                    BinaryOperation.Operator.RShiftLogical => (long)((ulong)lhs >> (int)rhs),
                    _ => throw new NotSupportedException(binary.Op.ToString())
                };
            case ConditionNode condition:
                var left = Evaluate(condition.Lhs);
                var right = Evaluate(condition.Rhs);
                var result = condition.Op switch
                {
                    Comparison.Operand.Equal => left == right,
                    Comparison.Operand.NotEqual => left != right,
                    Comparison.Operand.Greater => left > right,
                    Comparison.Operand.GreaterEqual => left >= right,
                    Comparison.Operand.Less => left < right,
                    Comparison.Operand.LessEqual => left <= right,
                    _ => throw new NotSupportedException(condition.Op.ToString())
                };
                return result ? 1 : 0;
            case CallFunctionNode call:
                var name = call.Symbol?.Name ?? throw new InvalidOperationException("Unnamed test call.");
                Calls.Add(name);
                var arguments = call.Arguments.Select((argument, index) =>
                    index < call.ParameterTypes.Length && call.ParameterTypes[index] is IntType type
                        ? ConvertInteger(Evaluate(argument), type) : Evaluate(argument)).ToArray();
                if (name == "func0x1BE7")
                    ValidationArguments.AddRange(arguments);
                if (name == "__syscall")
                    Syscalls.Add(arguments);
                var returnValue = _callResults?.GetValueOrDefault(name)
                    ?? (name == "__syscall" ? _syscallResult
                        : name == "func0x1BE7" ? _validationResult : 0);
                if (call.Result is not null) Assign(call.Result, returnValue);
                if (_noReturn == name) _pc = _code.Count;
                if (_callLimit is { } limit && Calls.Count >= limit) _pc = _code.Count;
                return returnValue;
            default:
                throw new NotSupportedException($"Test AST expression: {node.GetType().Name}");
        }
    }

    private static long ConvertInteger(long value, TypeInfo type)
    {
        var raw = unchecked((ulong)value);
        var bits = type.Size * 8;
        raw &= bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        return type is IntType { Signed: not false } && bits < 64
            ? unchecked((long)((raw ^ (1UL << (bits - 1))) - (1UL << (bits - 1))))
            : unchecked((long)raw);
    }
}
