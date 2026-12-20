using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;

namespace MistSiteMonitor.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string message = "Expected true") { if (!condition) throw new AssertionException(message); }
    public static void False(bool condition, string message = "Expected false") { if (condition) throw new AssertionException(message); }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{message ?? "Values differ"}: expected <{expected}> but got <{actual}>");
    }

    public static void Null(object? value, string message = "Expected null") { if (value is not null) throw new AssertionException($"{message}: got <{value}>"); }
    public static void NotNull(object? value, string message = "Expected a value") { if (value is null) throw new AssertionException(message); }

    public static void Contains(string expectedSubstring, string actual)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
            throw new AssertionException($"Expected text to contain <{expectedSubstring}> but was <{actual}>");
    }

    public static void DoesNotContain(string unexpected, string actual)
    {
        if (actual is not null && actual.Contains(unexpected, StringComparison.Ordinal))
            throw new AssertionException($"Text must not contain <{unexpected}> but was <{actual}>");
    }

    public static TException Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException ex) { return ex; }
        catch (Exception ex) { throw new AssertionException($"Expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}"); }
        throw new AssertionException($"Expected {typeof(TException).Name} but nothing was thrown");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException ex) { return ex; }
        catch (Exception ex) { throw new AssertionException($"Expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}"); }
        throw new AssertionException($"Expected {typeof(TException).Name} but nothing was thrown");
    }
}

/// <summary>Fake HTTP server: records requests and replies with scripted responses.</summary>
public sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    public List<HttpRequestMessage> Requests { get; } = new();

    public FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) => _responder = responder;

    public static FakeHttpHandler Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(Response(json, status)));

    public static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests) Requests.Add(request);
        return _responder(request, cancellationToken);
    }
}

public sealed class ManualClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by) => Now += by;
}

public static class TestRunner
{
    public static async Task<int> RunAsync(string? filter)
    {
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
                .Select(m => (Type: t, Method: m)))
            .Where(x => filter is null || $"{x.Type.Name}.{x.Method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.Name).ThenBy(x => x.Method.Name)
            .ToList();

        int passed = 0, failed = 0;
        var sw = Stopwatch.StartNew();
        string? currentGroup = null;
        foreach (var (type, method) in tests)
        {
            if (type.Name != currentGroup)
            {
                currentGroup = type.Name;
                Console.WriteLine();
                Console.WriteLine(currentGroup);
            }
            try
            {
                var instance = method.IsStatic ? null : Activator.CreateInstance(type);
                var result = method.Invoke(instance, null);
                if (result is Task task)
                {
                    var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(20)));
                    if (finished != task) throw new AssertionException("Test timed out after 20s");
                    await task;
                }
                passed++;
                Console.WriteLine($"  PASS  {method.Name}");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
                failed++;
                Console.WriteLine($"  FAIL  {method.Name}");
                Console.WriteLine($"        {inner.GetType().Name}: {inner.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{passed} passed, {failed} failed, {tests.Count} total ({sw.Elapsed.TotalSeconds:0.0}s)");
        return failed == 0 && tests.Count > 0 ? 0 : 1;
    }
}

public static class Program
{
    public static Task<int> Main(string[] args) => TestRunner.RunAsync(args.FirstOrDefault());
}
