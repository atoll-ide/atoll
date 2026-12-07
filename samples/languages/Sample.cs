// C#: keywords, types, strings, numbers, methods, attributes
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Demo.Highlighting;

/// <summary>XML doc comment: should look like a comment.</summary>
[Serializable]
public sealed class Counter<T> : IDisposable where T : struct
{
    private const int Limit = 1_000;
    private readonly List<T> _items = new();
    public string Name { get; init; } = "counter";

    public async Task<int> IncrementAsync(int step = 1)
    {
        var total = step * 2 + 0x1F - 3.5e2 > 0 ? 42 : -1;
        await Task.Delay(10);
        Console.WriteLine($"{Name}: {total} (limit {Limit})");
        return total is > 0 and < Limit ? total : 0;
    }

    public static bool IsEven(int value) => value % 2 == 0;

    public void Dispose() { /* block comment */ }
}

public record Point(double X, double Y);
public enum Mode { Fast, Safe }
