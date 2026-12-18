using ILGPU;
using ILGPU.Backends.OpenCL;
using ILGPU.IR;
using ILGPU.IR.Intrinsics;
using ILGPU.IR.Values;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// ILGPU 1.5 emits signed OpenCL arithmetic even for unchecked C# ulong operations.
/// Signed overflow is undefined in OpenCL: AMD's optimizer folds the XXH64 tail product
/// to 0x8000000000000000. Emit unsigned arithmetic to preserve C#'s modulo semantics.
/// This only overrides OpenCL code generation; CUDA and managed evaluation are unchanged.
/// </summary>
internal static class OpenClWrappingArithmetic
{
    public static void Register(Context.Builder builder)
    {
        foreach (var kind in new[] { BinaryArithmeticKind.Add, BinaryArithmeticKind.Sub,
                     BinaryArithmeticKind.Mul, BinaryArithmeticKind.Shl })
        foreach (var width in new[] { BasicValueType.Int32, BasicValueType.Int64 })
            builder.GetIntrinsicManager().RegisterBinaryArithmetic(kind, width,
                new CLIntrinsic(typeof(OpenClWrappingArithmetic), nameof(Generate), IntrinsicImplementationMode.GenerateCode));
    }

    public static void Generate(CLBackend backend, CLCodeGenerator generator, Value value)
    {
        var binary = (BinaryArithmeticValue)value;
        var left = generator.Load(binary.Left);
        var right = generator.Load(binary.Right);
        var target = generator.Allocate(binary);
        string type = binary.BasicValueType == BasicValueType.Int64 ? "ulong" : "uint";
        string op = binary.Kind switch {
            BinaryArithmeticKind.Add => "+", BinaryArithmeticKind.Sub => "-",
            BinaryArithmeticKind.Mul => "*", BinaryArithmeticKind.Shl => "<<",
            _ => throw new NotSupportedException(),
        };
        using var statement = generator.BeginStatement(target);
        statement.AppendCast(type); statement.AppendArgument(left);
        statement.AppendCommand(op);
        statement.AppendCast(type); statement.AppendArgument(right);
    }
}

