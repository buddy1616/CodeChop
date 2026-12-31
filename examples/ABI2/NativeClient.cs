#:property PublishAot=false
using System.Runtime.InteropServices;

class NativeClient
{
    [DllImport("Core", EntryPoint = "probe", CallingConvention = CallingConvention.Cdecl)]
    static extern int Probe(int seed);

    static void Main()
    {
        Parallel.For(0, 1000, seed =>
        {
            if (Probe(seed) != seed) throw new Exception("Native result mismatch");
        });
        Console.WriteLine("P/Invoke OK");
    }
}
