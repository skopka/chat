namespace TimelineLoad;

internal static class History
{
    internal static string Line(int number) =>
        $"Synthetic row {number:D5} " + new string('x', number % 11 == 0 ? 420 : 8 + number % 85);
}
