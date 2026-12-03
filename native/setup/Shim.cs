// Setup compiles src\Shell\Startup.cs on its own (without Core): these stand in for Core's self-test hooks.
namespace Mochi
{
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public class SelfTestAttribute : System.Attribute { }

    public static class Check
    {
        public static int Failed;
        public static void That(bool ok, string what) { System.Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) Failed++; }
    }
}
