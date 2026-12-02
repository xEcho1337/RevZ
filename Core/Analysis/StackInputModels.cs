using System.Collections.Generic;
using RevZ.Core.IR;

namespace RevZ.Core.Analysis;

internal sealed record StackInput(Value Buffer, ulong? MaximumBytes, bool NullTerminated, bool Unbounded = false);

internal static class StackInputModels
{
    public static string? Name(Call call) => call.FunctionTarget?.Name.Split('@')[0];

    public static IEnumerable<StackInput> GetInputs(Call call, StackValueResolver values)
    {
        var arguments = call.Arguments;

        switch (Name(call))
        {
            case "read" or "__read" or "recv" or "recvfrom" when arguments.Length >= 3:
                yield return new StackInput(arguments[1], values.UnsignedConstant(arguments[2]), false);
                break;
            case "fgets" when arguments.Length >= 3:
                var limit = values.Constant(arguments[1]);
                yield return new StackInput(arguments[0], limit is null ? null : (ulong)System.Math.Max(0, limit.Value), true);
                break;
            case "gets" when arguments.Length >= 1:
                yield return new StackInput(arguments[0], null, true, true);
                break;
            case "scanf" or "__isoc99_scanf" or "__isoc23_scanf" when arguments.Length >= 1:
            case "fscanf" or "__isoc99_fscanf" or "__isoc23_fscanf" when arguments.Length >= 2:
                var formatIndex = Name(call)!.EndsWith("fscanf") ? 1 : 0;
                var format = values.String(arguments[formatIndex]);

                if (format is null)
                    yield break;

                foreach (var conversion in ScanFormat(format))
                {
                    var argumentIndex = formatIndex + 1 + conversion.Argument;

                    if (argumentIndex >= arguments.Length)
                        yield break;

                    yield return new StackInput(arguments[argumentIndex], conversion.Bytes, conversion.Terminated,
                        conversion.Terminated && conversion.Bytes is null);
                }

                break;
        }
    }

    // Narrow character conversions only. Unsupported/positional formats are left unresolved.
    private static IEnumerable<(int Argument, ulong? Bytes, bool Terminated)> ScanFormat(string format)
    {
        var argument = 0;

        for (var index = 0; index < format.Length; index++)
        {
            if (format[index] != '%' || ++index >= format.Length)
                continue;

            if (format[index] == '%')
                continue;

            var suppressed = format[index] == '*';

            if (suppressed)
                index++;

            var widthStart = index;

            while (index < format.Length && char.IsAsciiDigit(format[index]))
                index++;

            long? width = long.TryParse(format[widthStart..index], out var parsed) ? parsed : null;

            if (index >= format.Length || format[index] == '$')
                yield break;

            var lengthStart = index;

            while (index < format.Length && "hljztL".Contains(format[index]))
                index++;

            if (index >= format.Length || !"diouxXaAeEfFgGcspn[".Contains(format[index]))
                yield break;

            var narrow = index == lengthStart;
            var conversion = format[index];

            if (conversion == '[')
            {
                index++;

                if (index < format.Length && format[index] == '^')
                    index++;

                if (index < format.Length && format[index] == ']')
                    index++;

                while (index < format.Length && format[index] != ']')
                    index++;

                if (index >= format.Length)
                    yield break;
            }

            if (suppressed)
                continue;

            if (narrow && conversion is 's' or '[' or 'c')
            {
                var bytes = conversion == 'c' ? width ?? 1
                    : width is > 0 and < long.MaxValue ? width + 1 : null;
                yield return (argument, bytes is null ? null : (ulong)bytes.Value, conversion != 'c');
            }

            argument++;
        }
    }
}
