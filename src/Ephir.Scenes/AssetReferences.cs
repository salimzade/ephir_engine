namespace Ephir.Scenes;

/// <summary>Finds and changes the asset paths a loaded scene uses (members marked <see cref="AssetAttribute"/>, prefabs, prefab links).</summary>
public static class AssetReferences
{
    /// <summary>
    /// Points everything in <paramref name="scene"/> that uses the asset at <paramref name="from"/> to <paramref name="to"/>
    /// (after the file was renamed or moved). Returns how many values changed.
    /// </summary>
    public static int Rename(Scene scene, string from, string to)
    {
        from = from.Replace('\\', '/');
        to = to.Replace('\\', '/');
        int changed = 0;
        if (Same(scene.Path, from))
        {
            scene.Path = to;
            changed++;
        }
        foreach (var e in scene.All())
        {
            if (Same(e.PrefabPath, from))
            {
                e.PrefabPath = to;
                changed++;
            }
            foreach (var c in e.Components)
                foreach (var m in Members.Of(c.GetType()))
                {
                    var value = m.GetValue(c);
                    switch (value)
                    {
                        case string s when m.Asset is not null && Same(s, from):
                            m.SetValue(c, to);
                            changed++;
                            break;
                        case Prefab p when Same(p.Path, from):
                            m.SetValue(c, new Prefab(to));
                            changed++;
                            break;
                        case not null when m.Asset is not null && MemberValues.ElementType(m.Type) == typeof(string):
                            var items = MemberValues.Items(value);
                            if (!items.Any(i => Same(i as string, from))) break;
                            m.SetValue(c, MemberValues.Collection(items.Select(i => Same(i as string, from) ? to : i).ToList(), m.Type));
                            changed++;
                            break;
                    }
                }
        }
        if (changed > 0) Prefabs.Forget(from);
        return changed;
    }

    static bool Same(string? path, string asset) =>
        path is not null && string.Equals(path.Replace('\\', '/'), asset, StringComparison.OrdinalIgnoreCase);
}
