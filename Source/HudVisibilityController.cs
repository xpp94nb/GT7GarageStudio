using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace GT7GarageStudio
{
    // Containers also host native UI services and event dispatch. Keep every
    // main root/container alive and hide only verified drawable leaves.
    internal sealed class HudVisibilityController
    {
        private readonly GameBackend backend;
        private readonly ProcessMemory memory;
        private readonly Func<double> clock;
        private readonly List<Change> changes = new List<Change>();
        private Owner owner;
        private double nextDiscovery;
        private double nextUpdate;
        internal bool Enabled { get; private set; }
        internal bool HasPendingChanges { get { return changes.Count != 0; } }

        private sealed class Owner
        {
            internal ulong Manager, Update;
            internal ulong[] Contexts;
        }
        private sealed class Widget
        {
            internal ulong Address, Vtable, Instance, Name, Project, Context, Parent, ParentList, ChildList;
            internal ulong Previous, Next, First, Last;
            internal bool HasScene;
            internal readonly List<Widget> Children = new List<Widget>();
            internal Root Root;
            internal Widget Ancestor;
        }
        private sealed class Root
        {
            internal int Index;
            internal bool Cursor;
            internal Widget Widget;
        }
        private sealed class Tree
        {
            internal Owner Owner;
            internal readonly Dictionary<ulong, Widget> Widgets = new Dictionary<ulong, Widget>();
            internal readonly List<Root> Roots = new List<Root>();
            internal readonly List<Widget> Targets = new List<Widget>();
            internal int SceneCount;
        }
        private sealed class Change
        {
            internal Widget Widget;
            internal uint Original;
        }
        private sealed class Validation
        {
            internal readonly Dictionary<ulong, byte[]> Nodes = new Dictionary<ulong, byte[]>();
            internal readonly Dictionary<ulong, byte[]> Lists = new Dictionary<ulong, byte[]>();
            internal readonly Dictionary<ulong, byte[]> Contexts = new Dictionary<ulong, byte[]>();
            internal readonly Dictionary<Root, bool> Roots = new Dictionary<Root, bool>();
        }

        internal HudVisibilityController(GameBackend backend)
            : this(backend, delegate { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }) { }
        internal HudVisibilityController(GameBackend backend, Func<double> clock)
        {
            if (backend == null) throw new ArgumentNullException("backend");
            if (clock == null) throw new ArgumentNullException("clock");
            this.backend = backend; memory = backend.Memory; this.clock = clock;
        }
        private static bool Pointer(ulong value)
        { return value >= 0x10000 && value <= 0x7FFFFFFEFFFFUL && (value & 7) == 0; }
        private static ulong Q(byte[] data, int offset) { return BitConverter.ToUInt64(data, offset); }
        private static uint D(byte[] data, int offset) { return BitConverter.ToUInt32(data, offset); }
        private static bool KnownWidget(ulong relative)
        {
            switch (relative)
            {
                case 0x5346ED8: case 0x5347F58: case 0x534A2D0: case 0x53509B0:
                case 0x5378788: case 0x536B898: case 0x536CE78: case 0x53519E0:
                case 0x5385288: case 0x53751F0: case 0x537A3C8: case 0x53533C8:
                case 0x512B468: return true;
                default: return false;
            }
        }
        private Owner ReadOwner()
        {
            ulong manager = memory.U64(memory.Base + memory.Layout.MenuInstance);
            if (!Pointer(manager) || memory.U64(manager) != memory.Base + memory.Layout.MenuManager)
                throw new InvalidOperationException("游戏界面管理器校验失败。");
            ulong update = memory.U64(manager + 0xA8);
            if (!Pointer(update)) throw new InvalidOperationException("游戏界面上下文无效。");
            byte[] data = memory.Read(update, 0x6DC);
            uint count = D(data, 0x6D8);
            if (Q(data, 0) != memory.Base + memory.Layout.MenuUpdate || Q(data, 0x20) != manager || count < 1 || count > 6)
                throw new InvalidOperationException("游戏界面上下文归属校验失败。");
            ulong[] contexts = new ulong[count];
            for (int i = 0; i < contexts.Length; ++i)
            {
                contexts[i] = Q(data, 0x6A8 + i * 8);
                if (!Pointer(contexts[i])) throw new InvalidOperationException("游戏界面绘制上下文无效。");
                byte[] context = memory.Read(contexts[i], 0x58);
                if (Q(context, 0) != memory.Base + memory.Layout.RenderContext || Q(context, 0x20) != update || D(context, 0x50) != i)
                    throw new InvalidOperationException("游戏界面绘制上下文归属已改变。");
            }
            return new Owner { Manager = manager, Update = update, Contexts = contexts };
        }
        private static bool SameOwner(Owner a, Owner b)
        {
            return a != null && b != null && a.Manager == b.Manager && a.Update == b.Update && a.Contexts.SequenceEqual(b.Contexts);
        }
        private bool OwnerPresent()
        {
            try { return SameOwner(owner, ReadOwner()); }
            catch (InvalidOperationException) { return false; }
            // IOException propagates: a transient read failure is not proof
            // that any saved UI object was destroyed.
        }
        private Tree ReadTree()
        {
            Tree tree = new Tree { Owner = ReadOwner() };
            for (int i = 0; i < tree.Owner.Contexts.Length; ++i)
            {
                ulong context = tree.Owner.Contexts[i];
                byte[] data = memory.Read(context + 0x200, 0x10);
                ulong begin = Q(data, 0), end = Q(data, 8);
                if (end < begin || (end - begin) % 8 != 0 || end - begin > 512 || (begin != end && !Pointer(begin)))
                    throw new InvalidOperationException("游戏界面根节点列表超出验证范围。");
                if (end != begin)
                {
                    byte[] roots = memory.Read(begin, (int)(end - begin));
                    for (int at = 0; at < roots.Length; at += 8) AddRoot(tree, Q(roots, at), i, false);
                }
                ulong cursor = memory.U64(context + 0x708);
                if (cursor != 0) AddRoot(tree, cursor, i, true);
            }
            if (tree.SceneCount == 0) throw new InvalidOperationException("未找到可保留的三维车库画面，已拒绝隐藏界面。");
            foreach (Root root in tree.Roots) SelectTargets(root.Widget, tree.Targets);
            if (!SameOwner(tree.Owner, ReadOwner())) throw new InvalidOperationException("读取时游戏界面上下文已改变。");
            return tree;
        }
        private void AddRoot(Tree tree, ulong address, int index, bool cursor)
        {
            Widget existing;
            if (tree.Widgets.TryGetValue(address, out existing))
            {
                if (existing.Context != tree.Owner.Contexts[index] || existing.Ancestor != null)
                    throw new InvalidOperationException("游戏界面根节点重复或归属不匹配。");
                return;
            }
            Root root = new Root { Index = index, Cursor = cursor };
            root.Widget = Walk(tree, address, root, null, 0);
            if (root.Widget.Vtable != memory.Base + memory.Layout.RootWindow)
                throw new InvalidOperationException("游戏界面根节点类型尚未验证。");
            tree.Roots.Add(root);
        }
        private Widget Walk(Tree tree, ulong address, Root root, Widget parent, int depth)
        {
            if (!Pointer(address) || depth > 128 || tree.Widgets.Count >= 8192 || tree.Widgets.ContainsKey(address))
                throw new InvalidOperationException("游戏界面组件树重复或超过验证范围。");
            byte[] data = memory.Read(address, 0x180);
            ulong vtable = Q(data, 0);
            if (vtable < memory.Base || !KnownWidget(memory.Layout.WidgetId(vtable - memory.Base)) || Q(data, memory.Layout.WidgetContext) != tree.Owner.Contexts[root.Index])
                throw new InvalidOperationException("遇到尚未验证的游戏界面组件，已停止隐藏。");
            Widget item = new Widget { Address = address, Vtable = vtable, Instance = Q(data, 0x20), Name = Q(data, 0x28),
                Project = Q(data, memory.Layout.WidgetProject), Context = Q(data, memory.Layout.WidgetContext), ParentList = Q(data, memory.Layout.WidgetList), Parent = Q(data, memory.Layout.WidgetParent),
                Previous = Q(data, memory.Layout.WidgetPrevious), Next = Q(data, memory.Layout.WidgetNext), ChildList = Q(data, memory.Layout.WidgetChildren), Root = root, Ancestor = parent,
                HasScene = vtable == memory.Base + memory.Layout.SceneFace };
            if (parent != null && (item.Parent != parent.Address || item.ParentList != parent.ChildList))
                throw new InvalidOperationException("游戏界面父子组件归属不匹配。");
            if (item.HasScene) ++tree.SceneCount;
            tree.Widgets.Add(address, item);
            if (item.ChildList != 0)
            {
                if (!Pointer(item.ChildList)) throw new InvalidOperationException("游戏界面子节点列表无效。");
                byte[] header = memory.Read(item.ChildList, 0x20);
                if (Q(header, 8) != address) throw new InvalidOperationException("游戏界面子节点列表归属不匹配。");
                item.First = Q(header, 0x10); item.Last = Q(header, 0x18);
                if (Q(header, 0) == memory.Base + memory.Layout.PieSeries && vtable == memory.Base + memory.Layout.PieChart)
                    return item; // PieSeries derives mNode, not mWidget.
                if (Q(header, 0) != memory.Base + memory.Layout.ChildList)
                    throw new InvalidOperationException("游戏界面子节点列表类型尚未验证。");
                ulong child = item.First, previous = 0;
                while (child != 0)
                {
                    Widget next = Walk(tree, child, root, item, depth + 1);
                    if (next.Previous != previous) throw new InvalidOperationException("游戏界面相邻组件链接不匹配。");
                    item.Children.Add(next); item.HasScene |= next.HasScene;
                    previous = child; child = next.Next;
                }
                if (previous != item.Last) throw new InvalidOperationException("游戏界面子节点列表已改变。");
                if (!header.SequenceEqual(memory.Read(item.ChildList, 0x20)))
                    throw new InvalidOperationException("读取时游戏界面子节点列表已改变。");
            }
            return item;
        }
        private void SelectTargets(Widget item, List<Widget> targets)
        {
            // This rule includes CursorProject: cursor roots also participate
            // in native context scheduling. Never hide any root or container.
            if (item.Children.Count == 0 && !item.HasScene)
            {
                switch (memory.Layout.WidgetId(item.Vtable - memory.Base))
                {
                    case 0x5346ED8: // mColorFace
                    case 0x534A2D0: // mImageFace
                    case 0x53533C8: // mTextFace
                    case 0x5378788: // mNumberFormat
                    case 0x536B898: // mFrameImageFace
                    case 0x537A3C8: // mPieChart (its series are mNode, not UI children)
                        targets.Add(item); return;
                }
            }
            foreach (Widget child in item.Children) SelectTargets(child, targets);
        }
        private byte[] Cached(Validation validation, ulong address)
        {
            byte[] data;
            if (!validation.Nodes.TryGetValue(address, out data)) validation.Nodes.Add(address, data = memory.Read(address, 0x180));
            return data;
        }
        private bool RootPresent(Root root, Validation validation)
        {
            bool present;
            if (!validation.Roots.TryGetValue(root, out present))
                validation.Roots.Add(root, present = ReadRootPresent(root, validation));
            return present;
        }
        private bool ReadRootPresent(Root root, Validation validation)
        {
            ulong context = owner.Contexts[root.Index]; byte[] data;
            if (!validation.Contexts.TryGetValue(context, out data)) validation.Contexts.Add(context, data = memory.Read(context, 0x710));
            if (Q(data, 0) != memory.Base + memory.Layout.RenderContext || Q(data, 0x20) != owner.Update || D(data, 0x50) != root.Index) return false;
            if (root.Cursor) return Q(data, 0x708) == root.Widget.Address;
            ulong begin = Q(data, 0x200), end = Q(data, 0x208);
            if (end < begin || (end - begin) % 8 != 0 || end - begin > 512 || (begin != end && !Pointer(begin))) return false;
            if (begin == end) return false;
            byte[] list = memory.Read(begin, (int)(end - begin));
            for (int i = 0; i < list.Length; i += 8) if (Q(list, i) == root.Widget.Address) return true;
            return false;
        }
        private bool WidgetPresent(Widget widget, Validation validation)
        {
            if (!RootPresent(widget.Root, validation)) return false;
            for (Widget at = widget; at != null; at = at.Ancestor)
            {
                byte[] data = Cached(validation, at.Address);
                if (Q(data, 0) != at.Vtable || Q(data, 0x20) != at.Instance || Q(data, 0x28) != at.Name ||
                    Q(data, memory.Layout.WidgetProject) != at.Project || Q(data, memory.Layout.WidgetContext) != at.Context ||
                    Q(data, memory.Layout.WidgetList) != at.ParentList || Q(data, memory.Layout.WidgetParent) != at.Parent) return false;
                if (at.Ancestor != null)
                {
                    byte[] parent = Cached(validation, at.Parent), list;
                    if (Q(parent, memory.Layout.WidgetChildren) != at.ParentList || !Pointer(at.ParentList)) return false;
                    if (!validation.Lists.TryGetValue(at.ParentList, out list))
                        validation.Lists.Add(at.ParentList, list = memory.Read(at.ParentList, 0x20));
                    if (Q(list, 0) != memory.Base + memory.Layout.ChildList || Q(list, 8) != at.Parent) return false;
                    ulong previous = Q(data, memory.Layout.WidgetPrevious), next = Q(data, memory.Layout.WidgetNext);
                    if (previous == 0 ? Q(list, 0x10) != at.Address : !Pointer(previous) || Q(Cached(validation, previous), memory.Layout.WidgetNext) != at.Address) return false;
                    if (next == 0 ? Q(list, 0x18) != at.Address : !Pointer(next) || Q(Cached(validation, next), memory.Layout.WidgetPrevious) != at.Address) return false;
                }
            }
            return true;
        }
        private void WriteVisible(Widget widget, uint bits)
        {
            // Bit30 is byte+24F bit6. Keep the actual write one byte wide so
            // the adjacent style bytes are never included in our write range.
            byte current = memory.U8(widget.Address + memory.Layout.VisibilityFlags + 3);
            byte updated = (byte)((uint)(current & 0xBF) | ((bits >> 24) & 0x40U));
            if (current != updated) memory.Write(widget.Address + memory.Layout.VisibilityFlags + 3, new byte[] { updated });
        }
        private bool TargetTopologyChanged(Widget widget, Validation validation)
        {
            byte[] data = Cached(validation, widget.Address);
            if (Q(data, memory.Layout.WidgetChildren) != widget.ChildList) return true;
            if (widget.ChildList == 0) return false;
            byte[] header = memory.Read(widget.ChildList, 0x20);
            return Q(header, 8) != widget.Address || Q(header, 0x10) != widget.First || Q(header, 0x18) != widget.Last;
        }
        private void Discover(Tree tree)
        {
            if (owner != null && !SameOwner(owner, tree.Owner)) throw new InvalidOperationException("游戏界面管理器已重建，请先还原后重新启用。");
            owner = tree.Owner;
            HashSet<ulong> targets = new HashSet<ulong>(tree.Targets.Select(delegate(Widget widget) { return widget.Address; }));
            Validation validation = new Validation();
            for (int i = changes.Count - 1; i >= 0; --i)
            {
                Change change = changes[i];
                if (targets.Contains(change.Widget.Address)) continue;
                if (WidgetPresent(change.Widget, validation)) WriteVisible(change.Widget, change.Original);
                changes.RemoveAt(i);
            }
            foreach (Widget target in tree.Targets)
            {
                Change existing = changes.Find(delegate(Change change) { return change.Widget.Address == target.Address; });
                if (existing != null)
                {
                    if (!WidgetPresent(existing.Widget, validation)) throw new InvalidOperationException("隐藏的游戏界面组件归属已改变。");
                    existing.Widget = target;
                }
                else
                {
                    if (!WidgetPresent(target, validation)) throw new InvalidOperationException("隐藏前游戏界面组件归属已改变。");
                    changes.Add(new Change { Widget = target, Original = (uint)(memory.U8(target.Address + memory.Layout.VisibilityFlags + 3) & 0x40) << 24 });
                }
            }
            nextDiscovery = clock() + .5;
        }
        internal void Enable()
        {
            if (Enabled) { Update(); return; }
            if (HasPendingChanges) throw new InvalidOperationException("界面还原尚未完成，请先重试还原。");
            if (!backend.SceneValid()) throw new InvalidOperationException("请先连接可验证的车库场景。");
            Tree tree = ReadTree();
            if (!backend.SceneValid()) throw new InvalidOperationException("读取界面时车库场景已改变。");
            owner = null; Discover(tree);
            nextUpdate = Double.NegativeInfinity;
            Enabled = true;
            Update();
        }
        internal void Update()
        {
            if (!Enabled) return;
            // Leaf selection deliberately owns more small drawables. Bound
            // remote reads to four checks per second instead of the 16 ms
            // camera-input timer; unchanged masks never cause a write.
            double now = clock();
            if (now < nextUpdate) return;
            if (!backend.SceneValid()) throw new InvalidOperationException("车库场景已改变，请还原游戏界面。");
            if (!OwnerPresent()) throw new InvalidOperationException("游戏界面管理器已重建，请还原后重试。");
            Validation validation = new Validation();
            bool discover = clock() >= nextDiscovery;
            if (!discover)
                foreach (Change change in changes)
                    if (!WidgetPresent(change.Widget, validation) || TargetTopologyChanged(change.Widget, validation)) { discover = true; break; }
            if (discover) { Discover(ReadTree()); validation = new Validation(); }
            if (!backend.SceneValid()) throw new InvalidOperationException("读取界面时车库场景已改变。");
            foreach (Change change in changes)
            {
                if (!WidgetPresent(change.Widget, validation)) throw new InvalidOperationException("游戏界面组件已重建，请还原后重试。");
                WriteVisible(change.Widget, 0);
            }
            nextUpdate = now + .25;
        }
        internal string Restore()
        {
            Enabled = false;
            nextUpdate = Double.NegativeInfinity;
            List<string> warnings = new List<string>(); Validation validation = new Validation();
            for (int i = changes.Count - 1; i >= 0; --i)
            {
                Change change = changes[i];
                try
                {
                    if (OwnerPresent() && WidgetPresent(change.Widget, validation)) WriteVisible(change.Widget, change.Original);
                    else warnings.Add("游戏界面组件已替换，跳过旧地址");
                    changes.RemoveAt(i);
                }
                catch (Exception error) { warnings.Add(error.Message); }
            }
            if (!HasPendingChanges) owner = null;
            return String.Join("；", warnings.Distinct().ToArray());
        }
    }
}
