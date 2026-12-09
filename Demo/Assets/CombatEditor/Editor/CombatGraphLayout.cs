using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CombatEditor.Authoring
{
    // View geometry only. Neither automatic layout nor manual positioning changes action assets.
    public sealed class CombatGraphLayout
    {
        public sealed class Connection
        {
            public int source, target;
            public readonly List<ActionTransition> transitions = new List<ActionTransition>();
            public Vector2[] path;
        }

        public static readonly Vector2 NodeSize = new Vector2(180, 64);
        readonly List<Connection> connections = new List<Connection>();
        readonly List<int>[] neighbours;
        readonly Vector2[] centers;
        public IReadOnlyList<Connection> Connections => connections;
        public int[] Incoming { get; }
        public int[] Outgoing { get; }
        public Rect Bounds { get; private set; }
        public Rect NodeRect(int index) => new Rect(centers[index] - NodeSize * .5f, NodeSize);

        public CombatGraphLayout(CombatActionSet set)
        {
            int count = set ? set.actions?.Count ?? 0 : 0;
            centers = new Vector2[count]; neighbours = new List<int>[count];
            Incoming = new int[count]; Outgoing = new int[count];
            for (int i = 0; i < count; i++) neighbours[i] = new List<int>();
            var ids = new Dictionary<string, int>();
            for (int i = 0; i < count; i++)
                if (!string.IsNullOrEmpty(set.actions[i]?.id) && !ids.ContainsKey(set.actions[i].id)) ids.Add(set.actions[i].id, i);
            var grouped = new Dictionary<(int, int), Connection>();
            for (int i = 0; i < count; i++)
            {
                if (set.actions[i] == null) continue;
                var group = CombatComboRules.FindGroup(set, set.actions[i].comboGroupId);
                foreach (var transition in CombatComboRules.EffectiveTransitions(set.actions[i], group))
                {
                    if (transition == null || string.IsNullOrEmpty(transition.targetId) || !ids.TryGetValue(transition.targetId, out int target)) continue;
                    if (!grouped.TryGetValue((i, target), out var connection))
                    {
                        connection = new Connection { source = i, target = target };
                        grouped.Add((i, target), connection); connections.Add(connection);
                    }
                    connection.transitions.Add(transition); Outgoing[i]++; Incoming[target]++;
                    if (i != target && !neighbours[i].Contains(target)) { neighbours[i].Add(target); neighbours[target].Add(i); }
                }
            }
            Arrange();
        }

        void Arrange()
        {
            var components = new List<List<int>>(); var visited = new bool[centers.Length];
            for (int i = 0; i < centers.Length; i++)
            {
                if (visited[i]) continue;
                var component = new List<int>(); var queue = new Queue<int>(); queue.Enqueue(i); visited[i] = true;
                while (queue.Count > 0)
                {
                    int node = queue.Dequeue(); component.Add(node);
                    foreach (int other in neighbours[node]) if (!visited[other]) { visited[other] = true; queue.Enqueue(other); }
                }
                components.Add(component);
            }
            var isolated = components.Where(items => items.Count == 1).SelectMany(items => items).ToList();
            components = components.Where(items => items.Count > 1).OrderByDescending(items => items.Count).ThenBy(items => items.Min()).ToList();
            if (isolated.Count > 0) components.Add(isolated);
            Rect main = Rect.zero; float sideY = 0;
            for (int c = 0; c < components.Count; c++)
            {
                var component = components[c]; LayoutComponent(component);
                Rect bounds = BoundsOf(component);
                if (c == 0) { main = bounds; sideY = bounds.yMin; continue; }
                // Disconnected subgraphs occupy a separate rail, outside the main network.
                Vector2 offset = new Vector2(main.xMax + 100 - bounds.xMin, sideY - bounds.yMin);
                foreach (int index in component) centers[index] += offset;
                sideY += bounds.height + 52;
            }
            if (centers.Length == 0) { Bounds = new Rect(0, 0, 1, 1); return; }
            Rect all = BoundsOf(Enumerable.Range(0, centers.Length));
            Vector2 shift = new Vector2(48 - all.xMin, 48 - all.yMin);
            for (int i = 0; i < centers.Length; i++) centers[i] += shift;
            RebuildRoutes();
        }

        void LayoutComponent(List<int> component)
        {
            if (component.All(i => neighbours[i].Count == 0))
            {
                float orbit = component.Count == 1 ? 0 : Mathf.Max(150, component.Count * 220 / (2 * Mathf.PI));
                for (int i = 0; i < component.Count; i++)
                {
                    float angle = -Mathf.PI * .5f + i * Mathf.PI * 2 / component.Count;
                    centers[component[i]] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * orbit;
                }
                ResolveOverlaps(component, -1); return;
            }
            // Pin the action with most distinct neighbours, using transition count to break ties.
            int hub = component.OrderByDescending(i => neighbours[i].Count).ThenByDescending(i => Incoming[i] + Outgoing[i]).ThenBy(i => i).First();
            var depth = new int[centers.Length]; var parents = new int[centers.Length];
            Array.Fill(depth, -1); depth[hub] = 0;
            var queue = new Queue<int>(); queue.Enqueue(hub);
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                foreach (int other in neighbours[node].OrderBy(i => i)) if (depth[other] < 0)
                { depth[other] = depth[node] + 1; parents[other] = node; queue.Enqueue(other); }
            }
            centers[hub] = Vector2.zero;
            float radius = Mathf.Max(220, neighbours[hub].Count * 205 / (2 * Mathf.PI));
            var first = component.Where(i => depth[i] == 1).OrderBy(i => i).ToList();
            for (int i = 0; i < first.Count; i++)
            {
                float angle = first.Count == 1 ? 0 : -Mathf.PI * .5f + i * Mathf.PI * 2 / first.Count;
                centers[first[i]] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            }
            int maxDepth = component.Max(i => depth[i]);
            for (int level = 2; level <= maxDepth; level++)
            {
                foreach (var siblings in component.Where(i => depth[i] == level).GroupBy(i => parents[i]))
                {
                    var items = siblings.OrderBy(i => i).ToList(); float angle = Mathf.Atan2(centers[siblings.Key].y, centers[siblings.Key].x);
                    for (int i = 0; i < items.Count; i++)
                    {
                        float spread = (i - (items.Count - 1) * .5f) * Mathf.Min(.7f, 210 / (radius * level));
                        centers[items[i]] = new Vector2(Mathf.Cos(angle + spread), Mathf.Sin(angle + spread)) * radius * level;
                    }
                }
            }
            // Relax related nodes together while retaining the central hub and radial branch structure.
            var forces = new Vector2[centers.Length];
            for (int step = 0; step < 120; step++)
            {
                foreach (int i in component) forces[i] = Vector2.zero;
                for (int a = 0; a < component.Count; a++) for (int b = a + 1; b < component.Count; b++)
                {
                    int i = component[a], j = component[b]; Vector2 delta = centers[i] - centers[j];
                    float distance = Mathf.Max(1, delta.magnitude); Vector2 direction = delta / distance;
                    Vector2 force = direction * (18000 / (distance * distance));
                    float x = NodeSize.x + 34 - Mathf.Abs(delta.x), y = NodeSize.y + 34 - Mathf.Abs(delta.y);
                    if (x > 0 && y > 0)
                        force += x < y ? new Vector2((delta.x >= 0 ? 1 : -1) * x * .35f, 0) : new Vector2(0, (delta.y >= 0 ? 1 : -1) * y * .35f);
                    forces[i] += force; forces[j] -= force;
                }
                foreach (int i in component) foreach (int j in neighbours[i]) if (i < j)
                {
                    Vector2 delta = centers[j] - centers[i];
                    Vector2 force = delta.normalized * (delta.magnitude - 210) * .045f;
                    forces[i] += force; forces[j] -= force;
                }
                foreach (int i in component)
                {
                    if (i == hub) continue;
                    Vector2 radial = centers[i];
                    forces[i] -= radial.normalized * (radial.magnitude - radius * depth[i]) * .025f;
                    centers[i] += Vector2.ClampMagnitude(forces[i], Mathf.Lerp(9, .8f, step / 119f));
                }
            }
            ResolveOverlaps(component, hub);
        }

        void ResolveOverlaps(List<int> component, int hub)
        {
            // Enforce rectangular clearance, including the routing margin around each node.
            for (int pass = 0; pass < 100; pass++)
            {
                bool moved = false;
                for (int a = 0; a < component.Count; a++) for (int b = a + 1; b < component.Count; b++)
                {
                    int i = component[a], j = component[b]; Vector2 delta = centers[i] - centers[j];
                    float x = NodeSize.x + 42 - Mathf.Abs(delta.x), y = NodeSize.y + 42 - Mathf.Abs(delta.y);
                    if (x <= 0 || y <= 0) continue;
                    Vector2 correction = x < y ? new Vector2((delta.x >= 0 ? 1 : -1) * (x + .1f), 0) : new Vector2(0, (delta.y >= 0 ? 1 : -1) * (y + .1f));
                    if (i == hub) centers[j] -= correction;
                    else if (j == hub) centers[i] += correction;
                    else { centers[i] += correction * .5f; centers[j] -= correction * .5f; }
                    moved = true;
                }
                if (!moved) break;
            }
        }

        Rect BoundsOf(IEnumerable<int> indices)
        {
            bool first = true; Rect bounds = Rect.zero;
            foreach (int index in indices)
            {
                Rect rect = NodeRect(index);
                bounds = first ? rect : Rect.MinMaxRect(Mathf.Min(bounds.xMin, rect.xMin), Mathf.Min(bounds.yMin, rect.yMin), Mathf.Max(bounds.xMax, rect.xMax), Mathf.Max(bounds.yMax, rect.yMax)); first = false;
            }
            return first ? new Rect(0, 0, 1, 1) : bounds;
        }

        public void MoveNode(int index, Vector2 position)
        { centers[index] = position + NodeSize * .5f; RebuildRoutes(); }

        void RebuildRoutes()
        {
            Bounds = BoundsOf(Enumerable.Range(0, centers.Length));
            foreach (var connection in connections) connection.path = Route(connection);
            // Include self loops and routed detours when fitting the complete graph.
            foreach (var connection in connections) foreach (Vector2 point in connection.path)
                Bounds = Rect.MinMaxRect(Mathf.Min(Bounds.xMin, point.x - 12), Mathf.Min(Bounds.yMin, point.y - 12), Mathf.Max(Bounds.xMax, point.x + 12), Mathf.Max(Bounds.yMax, point.y + 12));
        }

        static Vector2 Port(Rect rect, Vector2 direction, float offset)
        {
            float factor = Mathf.Min(Mathf.Abs(direction.x) > .0001f ? rect.width * .5f / Mathf.Abs(direction.x) : float.MaxValue,
                Mathf.Abs(direction.y) > .0001f ? rect.height * .5f / Mathf.Abs(direction.y) : float.MaxValue);
            Vector2 point = rect.center + direction * factor;
            if (Mathf.Abs(point.x - rect.xMin) < .1f || Mathf.Abs(point.x - rect.xMax) < .1f) point.y = Mathf.Clamp(point.y + offset, rect.yMin + 9, rect.yMax - 9);
            else point.x = Mathf.Clamp(point.x + offset, rect.xMin + 12, rect.xMax - 12);
            return point;
        }

        Vector2[] Route(Connection link)
        {
            Rect source = NodeRect(link.source), target = NodeRect(link.target);
            Vector2 from, to, outerFrom, outerTo;
            if (link.source == link.target)
            {
                from = new Vector2(source.center.x + 24, source.yMin); to = new Vector2(source.xMax, source.center.y);
                outerFrom = from + Vector2.down * 38; outerTo = to + Vector2.right * 38;
            }
            else
            {
                Vector2 direction = (target.center - source.center).normalized;
                if (direction == Vector2.zero) direction = Vector2.right;
                bool reciprocal = connections.Any(other => other.source == link.target && other.target == link.source);
                float offset = reciprocal ? (link.source < link.target ? -9 : 9) : 0;
                from = Port(source, direction, offset); to = Port(target, -direction, offset);
                Vector2 normalFrom = Mathf.Abs(from.x - source.xMin) < .1f ? Vector2.left : Mathf.Abs(from.x - source.xMax) < .1f ? Vector2.right : Mathf.Abs(from.y - source.yMin) < .1f ? Vector2.down : Vector2.up;
                Vector2 normalTo = Mathf.Abs(to.x - target.xMin) < .1f ? Vector2.left : Mathf.Abs(to.x - target.xMax) < .1f ? Vector2.right : Mathf.Abs(to.y - target.yMin) < .1f ? Vector2.down : Vector2.up;
                outerFrom = from + normalFrom * 20; outerTo = to + normalTo * 20;
            }
            var obstacles = new List<Rect>();
            for (int i = 0; i < centers.Length; i++)
            { Rect rect = NodeRect(i); rect.xMin -= 16; rect.yMin -= 16; rect.xMax += 16; rect.yMax += 16; obstacles.Add(rect); }
            var route = ShortestPath(outerFrom, outerTo, obstacles);
            var path = new List<Vector2> { from }; path.AddRange(route); path.Add(to); return path.ToArray();
        }

        static List<Vector2> ShortestPath(Vector2 from, Vector2 to, List<Rect> obstacles)
        {
            if (Visible(from, to, obstacles)) return new List<Vector2> { from, to };
            var points = new List<Vector2> { from, to };
            foreach (Rect rect in obstacles)
            {
                points.Add(new Vector2(rect.xMin - 1, rect.yMin - 1)); points.Add(new Vector2(rect.xMax + 1, rect.yMin - 1));
                points.Add(new Vector2(rect.xMax + 1, rect.yMax + 1)); points.Add(new Vector2(rect.xMin - 1, rect.yMax + 1));
            }
            int count = points.Count; var distance = new float[count]; var previous = new int[count]; var visited = new bool[count];
            Array.Fill(distance, float.MaxValue); Array.Fill(previous, -1); distance[0] = 0;
            for (int step = 0; step < count; step++)
            {
                int node = -1;
                for (int i = 0; i < count; i++) if (!visited[i] && (node < 0 || distance[i] < distance[node])) node = i;
                if (node < 0 || distance[node] == float.MaxValue || node == 1) break;
                visited[node] = true;
                for (int i = 0; i < count; i++)
                {
                    if (visited[i]) continue;
                    float candidate = distance[node] + Vector2.Distance(points[node], points[i]);
                    if (candidate < distance[i] && Visible(points[node], points[i], obstacles)) { distance[i] = candidate; previous[i] = node; }
                }
            }
            if (previous[1] < 0) return new List<Vector2> { from, to }; // User-overlapped nodes can make a port inaccessible.
            var result = new List<Vector2>();
            for (int i = 1; i >= 0; i = previous[i]) result.Add(points[i]); result.Reverse(); return result;
        }

        static bool Visible(Vector2 from, Vector2 to, List<Rect> obstacles)
        {
            foreach (Rect rect in obstacles)
            {
                // Slab intersection with an open rectangle permits routing along its boundary.
                float low = 0, high = 1; Vector2 delta = to - from;
                if (Slab(from.x, delta.x, rect.xMin + .01f, rect.xMax - .01f, ref low, ref high) &&
                    Slab(from.y, delta.y, rect.yMin + .01f, rect.yMax - .01f, ref low, ref high) && low < high) return false;
            }
            return true;
        }

        static bool Slab(float start, float delta, float min, float max, ref float low, ref float high)
        {
            if (Mathf.Abs(delta) < .0001f) return start > min && start < max;
            float a = (min - start) / delta, b = (max - start) / delta;
            low = Mathf.Max(low, Mathf.Min(a, b)); high = Mathf.Min(high, Mathf.Max(a, b)); return low <= high;
        }
    }
}
