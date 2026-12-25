using System.Reflection;

namespace Vultured;

/// <summary>Carries a change of settings over to the object that runs with them.</summary>
internal static class LiveValues
{
    /// <summary>
    /// Sets on <paramref name="live"/> each property that differs between <paramref name="before"/> and
    /// <paramref name="after"/>, two objects made from the old and the new settings. What both have alike keeps the value a
    /// script gave the live one, and its subscribers stay.
    /// </summary>
    public static void Carry<T>(T before, T after, T live) where T : class
    {
        foreach (var property in live.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property is not { GetMethod.IsPublic: true, SetMethod.IsPublic: true } || property.GetIndexParameters().Length > 0) continue;
            var value = property.GetValue(after);
            if (!Equals(property.GetValue(before), value)) property.SetValue(live, value);
        }
    }
}
