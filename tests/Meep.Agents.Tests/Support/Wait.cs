namespace Meep.Agents.Tests.Support;

/// <summary>Waits for a test's work, with a limit that turns a hang into a failure.</summary>
public static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The condition never came true.");
            await Task.Delay(5);
        }
    }

    public static async Task Until(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The condition never came true.");
            await Task.Delay(20);
        }
    }

    public static Task For(Task task) => task.WaitAsync(Limit);

    public static Task<T> For<T>(Task<T> task) => task.WaitAsync(Limit);

    public static string Join<T>(IEnumerable<T> values) => string.Join(",", values);
}
