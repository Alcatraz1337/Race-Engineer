using System.Runtime.CompilerServices;

namespace RaceEngineer.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Init() => Core.Log.WriteToFile = false;
}
