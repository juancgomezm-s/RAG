namespace Rag.Core;

public static class DependencyGraph
{
    // Kosaraju iterativo: evita que una cadena larga desborde la pila del proceso.
    public static List<List<string>> Cycles(IReadOnlyDictionary<string, WorkItem> tasks)
    {
        var nodes = tasks.Values.Where(x => x.State != WorkState.Obsoleta).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var edges = nodes.ToDictionary(x => x, x => tasks[x].DependsOn.Where(nodes.Contains).ToArray(), StringComparer.Ordinal);
        var reverse = nodes.ToDictionary(x => x, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var (from, targets) in edges) foreach (var to in targets) reverse[to].Add(from);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var root in nodes.Order(StringComparer.Ordinal))
        {
            if (!visited.Add(root)) continue;
            var stack = new Stack<(string Id, int Next)>();
            stack.Push((root, 0));
            while (stack.TryPop(out var frame))
            {
                if (frame.Next == edges[frame.Id].Length) { order.Add(frame.Id); continue; }
                stack.Push((frame.Id, frame.Next + 1));
                var child = edges[frame.Id][frame.Next];
                if (visited.Add(child)) stack.Push((child, 0));
            }
        }
        visited.Clear();
        var result = new List<List<string>>();
        foreach (var root in order.AsEnumerable().Reverse())
        {
            if (!visited.Add(root)) continue;
            var component = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.TryPop(out var node))
            {
                component.Add(node);
                foreach (var parent in reverse[node]) if (visited.Add(parent)) stack.Push(parent);
            }
            if (component.Count > 1 || edges[root].Contains(root, StringComparer.Ordinal))
                result.Add(component.Order(StringComparer.Ordinal).ToList());
        }
        return result.OrderBy(x => x[0], StringComparer.Ordinal).ToList();
    }
}
