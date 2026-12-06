using JobRadar.Smoke.Sqlite;

try
{
    SmokeTest.Run();
    Console.WriteLine("PASS: SQLite Native AOT smoke test");
    return 0;
}
catch (SmokeFailure failure)
{
    Console.Error.WriteLine($"FAIL: {failure.Message}");
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FAIL: unexpected {exception.GetType().Name}: {exception.Message}");
    return 1;
}
