internal static class TestStorage
{
    public static string Root => Environment.GetEnvironmentVariable("STS2_TEST_DIRECTORY")
        ?? Path.Combine(AppContext.BaseDirectory,"test-work");
}
