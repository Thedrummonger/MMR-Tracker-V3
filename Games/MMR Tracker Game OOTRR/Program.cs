using MMR_Tracker_Game_OOTRR;
using MMR_Tracker_Core.Extensions;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: dotnet \"MMR Tracker Game OOTRR.dll\" <output.logicpack.json>");
    return 1;
}
try
{
    var result = new OotrrPackExporter().Export(new LogicPackExportRequest(OutputPath: args[0]));
    Console.WriteLine(result.OutputPath);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
