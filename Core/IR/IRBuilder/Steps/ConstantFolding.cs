namespace Revbro.Core.IR.IRBuilder.Steps;

public static class ConstantFolding
{
    public static void Run(Function function)
    {
        foreach (var block in function.Blocks)
        {
            foreach (var (instr, _) in block.Instructions)
            {
                /*
                switch (instr)
                {
                    case BinaryOperation v:
                        if (v.LHS is Const _lhs && v.RHS is Const _rhs)
                        {
                            var lhs = _lhs.Immediate;
                            var rhs = _rhs.Immediate;

                            long res = v.Op switch
                            {
                                BinaryOperation.Operator.Add => lhs + rhs,
                                BinaryOperation.Operator.Sub => lhs - rhs,

                                BinaryOperation.Operator.LShift => lhs << rhs,
                                BinaryOperation.Operator.RShift => lhs >> rhs,

                                BinaryOperation.Operator.And => lhs & rhs,
                                BinaryOperation.Operator.Or => lhs | rhs,
                                BinaryOperation.Operator.Xor => lhs ^ rhs,
                            };

                            var _ = new Const();
                            function.Values.Add();

                            instr = new Copy(v.Result, res);

                            function.Values.Remove(v.LHS);
                            function.Values.Remove(v.RHS);
                        }
                        break;

                    case Comparison v:
                        break;
                }
                */
            }
        }
    }
}
