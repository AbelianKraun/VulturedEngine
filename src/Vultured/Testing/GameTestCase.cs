using System.Reflection;

namespace Vultured.Testing;

/// <summary>One test of a game.</summary>
/// <param name="Name">The class and the method, with the namespace.</param>
/// <param name="Scene">The scene it starts in, or null for the startup scene.</param>
internal sealed record GameTestCase(string Name, string Class, string Method, string? Scene, double TimeLimit, int Width, int Height)
{
    /// <summary>The tests among the types of a compiled project, by name.</summary>
    /// <exception cref="InvalidDataException">A method cannot be a test.</exception>
    public static GameTestCase[] Find(IEnumerable<Type> types) => [.. Methods(types).Select(entry => Describe(entry.Type, entry.Method, entry.Test))
        .OrderBy(test => test.Name, StringComparer.Ordinal)];

    /// <summary>Creates the class of the test and returns what runs the method.</summary>
    public (GameTest Test, Func<Task> Body) Create(IEnumerable<Type> types)
    {
        var (type, method, _) = Methods(types).First(entry => entry.Type.FullName == Class && entry.Method.Name == Method);
        var test = (GameTest)Activator.CreateInstance(type)!;
        if (method.ReturnType == typeof(void))
        {
            var run = method.CreateDelegate<Action>(test);
            return (test, () => { run(); return Task.CompletedTask; });
        }
        // The task of an async method that returns a value is a Task as well.
        return (test, method.CreateDelegate<Func<Task>>(test));
    }

    private static IEnumerable<(Type Type, MethodInfo Method, TestAttribute Test)> Methods(IEnumerable<Type> types) =>
        from type in types
        from method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        let test = method.GetCustomAttribute<TestAttribute>()
        where test is not null && !type.IsAbstract
        select (type, method, test);

    private static GameTestCase Describe(Type type, MethodInfo method, TestAttribute test)
    {
        var name = $"{type.FullName}.{method.Name}";
        if (!typeof(GameTest).IsAssignableFrom(type)) throw Invalid($"its class does not derive from {nameof(GameTest)}");
        if (type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null) throw Invalid("its class has no public constructor without parameters");
        if (!method.IsPublic || method.IsStatic || method.IsGenericMethod || method.GetParameters().Length > 0)
            throw Invalid("a test is a public instance method without parameters");
        if (method.ReturnType != typeof(void) && !typeof(Task).IsAssignableFrom(method.ReturnType)) throw Invalid("a test returns void or Task");
        // Nobody could tell when it ends.
        if (method.ReturnType == typeof(void) && method.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>() is not null)
            throw Invalid("an async test returns Task");
        if (!double.IsFinite(test.TimeLimit) || test.TimeLimit is <= 0 or > 86400) throw Invalid("the time limit must be from 0 to 86400 seconds");
        if (test.Width is < 16 or > 8192 || test.Height is < 16 or > 8192) throw Invalid("the picture must be from 16 to 8192 pixels wide and high");
        return new(name, type.FullName!, method.Name, test.Scene, test.TimeLimit, test.Width, test.Height);

        InvalidDataException Invalid(string reason) => new($"{name} cannot run: {reason}.");
    }
}
