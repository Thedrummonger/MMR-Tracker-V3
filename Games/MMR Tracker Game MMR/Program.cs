using MMR_Tracker_Core.Extensions;
using MMR_Tracker_Game_MMR.Exporting;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: dotnet \"MMR Tracker Game MMR.dll\" <casual|glitched|custom-logic.json> [output.logicpack.json]");
    return 1;
}
try
{
    var result = new MmrPackExporter().Export(new LogicPackExportRequest(args[0], args.Length == 2 ? args[1] : null));
    foreach (var message in result.Messages) Console.WriteLine(message);
    Console.WriteLine(result.OutputPath);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
