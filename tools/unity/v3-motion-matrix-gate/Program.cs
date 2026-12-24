using System;
using Mahjong.Validation;
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 2) { Console.Error.WriteLine("usage: gate <unity-xml> <exclusive-screenshot-directory>"); return 2; }
        try { string error = V3MotionMatrixGate.Validate(args[0], args[1]); Console.WriteLine(error.Length == 0 ? "MATRIX_GATE_PASS" : "MATRIX_GATE_FAIL " + error); return error.Length == 0 ? 0 : 1; }
        catch (Exception ex) { Console.Error.WriteLine("MATRIX_GATE_ERROR " + ex.Message); return 1; }
    }
}
