using System;
using System.Globalization;
using System.Threading;

namespace UnitTest
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            CultureInfo culture = CultureInfo.InvariantCulture;
            Thread.CurrentThread.CurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;

            bool showHelp;
            StressOptions options = StressOptions.Parse(args, out showHelp);
            if (showHelp)
            {
                StressOptions.PrintHelp();
                return options.HasError ? 2 : 0;
            }

            var runner = new StressRunner(options, Console.Out);
            RegisterTests(runner);
            int exitCode = runner.Run();

            if (options.Pause)
            {
                Console.WriteLine();
                Console.Write("Press any key to exit...");
                try
                {
                    Console.ReadKey(true);
                }
                catch
                {
                    // No interactive console available.
                }
                Console.WriteLine();
            }

            return exitCode;
        }

        static void RegisterTests(StressRunner runner)
        {
            runner.Add("Strings.Literals", StringTests.Literals);
            runner.Add("Strings.Operations", StringTests.Operations);
            runner.Add("Strings.Encoding", StringTests.Encoding);
            runner.Add("Constants.Numbers", ConstantTests.Numbers);
            runner.Add("Constants.Arrays", ConstantTests.Arrays);
            runner.Add("ControlFlow.Branches", ControlFlowTests.Branches);
            runner.Add("ControlFlow.Loops", ControlFlowTests.Loops);
            runner.Add("ControlFlow.Switches", ControlFlowTests.Switches);
            runner.Add("ControlFlow.Exceptions", ControlFlowTests.Exceptions);
            runner.Add("ControlFlow.Recursion", ControlFlowTests.Recursion);
            runner.Add("Generics.Methods", GenericTests.Methods);
            runner.Add("Generics.Types", GenericTests.Types);
            runner.Add("Generics.Linq", GenericTests.Linq);
            runner.Add("Calls.Bcl", CallTests.Bcl);
            runner.Add("Calls.Delegates", CallTests.Delegates);
            runner.Add("Calls.Expressions", CallTests.Expressions);
            runner.Add("Types.Enums", TypeTests.Enums);
            runner.Add("Types.Attributes", TypeTests.Attributes);
            runner.Add("Runtime.Reflection", RuntimeTests.Reflection);
            runner.Add("Runtime.Resources", RuntimeTests.Resources);
            runner.Add("Async.Tasks", AsyncIteratorTests.Tasks);
            runner.Add("Async.Iterators", AsyncIteratorTests.Iterators);
        }
    }
}
