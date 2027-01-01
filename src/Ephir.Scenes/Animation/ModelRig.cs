using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Animation;

/// <summary>
/// The entities that stand for a model's nodes, such as its bones. They are found by name, so they may be moved to other
/// parents, and animations of one model fit another with the same bone names. When a name repeats, the first node with
/// it is the first entity, and so on, in the order of the tree.
/// </summary>
sealed class ModelRig
{
    readonly Scene _scene;
    readonly Entity _root;
    readonly ModelData _model;
    readonly Entity?[] _entities;
    readonly int[] _parents;
    readonly int _found;
    int _version;

    ModelRig(Entity root, ModelData model, Entity?[] entities)
    {
        (_scene, _root, _model, _entities, _version) = (root.Scene, root, model, entities, root.Scene.Version);
        _found = entities.Count(e => e is not null);
        _parents = new int[model.Nodes.Count];
        Array.Fill(_parents, -1);
        for (int i = 0; i < model.Nodes.Count; i++)
            foreach (int c in model.Nodes[i].Children)
                if (c >= 0 && c < _parents.Length && c != i) _parents[c] = i;
    }

    public ModelData Model => _model;

    /// <summary>The entity for a node, or null when there is none.</summary>
    public Entity? this[int node] => _entities[node];

    /// <summary>The entities under <paramref name="root"/>. Models with an animator of their own (a rider on a horse) are left alone.</summary>
    public static ModelRig Under(Entity root, ModelData model)
    {
        var rig = new ModelRig(root, model, Match(root, model, withRoot: false));
        return rig._found > 0 ? rig : new ModelRig(root, model, Match(root, model, withRoot: true));
    }

    /// <summary>
    /// The bones for a skinned mesh: under the nearest parent that has them all, without leaving the animated model that
    /// the mesh is part of. Null when there are none, as for a mesh added by hand.
    /// </summary>
    public static ModelRig? ForSkin(Entity mesh, ModelData model, ModelSkin skin)
    {
        ModelRig? best = null;
        int most = 0;
        for (var e = mesh; e is not null; e = e.Parent)
        {
            bool last = e.Parent is null || e.GetComponent<ModelAnimator>() is not null;
            var rig = last ? Under(e, model) : new ModelRig(e, model, Match(e, model, withRoot: false));
            int found = skin.Joints.Count(j => rig._entities[j] is not null);
            if (found > most) (best, most) = (rig, found);
            if (last || found == skin.Joints.Length) break;
        }
        return best;
    }

    /// <summary>False when entities came, went or were renamed, so that the rig has to be found again.</summary>
    public bool IsCurrent(Entity user, ModelData model)
    {
        if (model != _model || user.Scene != _scene) return false;
        if (_version == _scene.Version) return true;
        if (_found < _entities.Length || _root.IsDestroyed || !user.IsSelfOrDescendantOf(_root)) return false;
        for (int i = 0; i < _entities.Length; i++)
            if (_entities[i] is not { IsDestroyed: false } e || e.Name != NameOf(_model.Nodes[i])) return false;
        _version = _scene.Version;
        return true;
    }

    /// <summary>Where a node is in the world. One without an entity stays at rest on its parent.</summary>
    public Matrix4x4 World(int node)
    {
        var rest = Matrix4x4.Identity;
        for (int steps = 0; node >= 0 && steps <= _parents.Length; steps++, node = _parents[node])
        {
            if (_entities[node] is { } e) return rest * e.Transform.WorldMatrix;
            rest *= _model.Nodes[node].Rest.Matrix;
        }
        return rest * _root.Transform.WorldMatrix;
    }

    static string NameOf(ModelNode node) => string.IsNullOrWhiteSpace(node.Name) ? "Entity" : node.Name; // as entities are named

    static Entity?[] Match(Entity root, ModelData model, bool withRoot)
    {
        var byName = new Dictionary<string, Queue<Entity>>();
        if (withRoot) Add(root);
        Collect(root);

        var result = new Entity?[model.Nodes.Count];
        var visited = new bool[model.Nodes.Count];
        foreach (int r in model.Roots) Visit(r);
        return result;

        void Add(Entity e)
        {
            if (!byName.TryGetValue(e.Name, out var same)) byName[e.Name] = same = new Queue<Entity>();
            same.Enqueue(e);
        }
        void Collect(Entity parent)
        {
            foreach (var e in parent.Children)
            {
                if (e.GetComponent<ModelAnimator>() is not null) continue;
                Add(e);
                Collect(e);
            }
        }
        void Visit(int node)
        {
            if (node < 0 || node >= visited.Length || visited[node]) return;
            visited[node] = true;
            if (byName.TryGetValue(NameOf(model.Nodes[node]), out var same) && same.TryDequeue(out var e)) result[node] = e;
            foreach (int c in model.Nodes[node].Children) Visit(c);
        }
    }
}
