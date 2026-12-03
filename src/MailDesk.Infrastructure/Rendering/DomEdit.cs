using AngleSharp.Dom;

namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 批次修改文件樹。逐一移除或取代子節點時，每次都要在父節點的子節點清單中找出它的位置，
/// 同一個父節點下有很多處修改（惡意郵件可以在一個元素下放幾萬個兄弟）時會變成平方時間；
/// 這裡同一個父節點的修改一次重建它的子節點清單。
/// </summary>
internal static class DomEdit
{
    // 子節點不超過這個數量的父節點逐一修改即可，重建反而要搬動所有兄弟
    private const int WideParentThreshold = 32;

    /// <summary>以新的節點取代每個節點（取代的清單是空的時移除它）。節點彼此可以是祖先與子孫。</summary>
    public static void Replace(IReadOnlyCollection<(INode Node, INode[] With)> edits)
    {
        foreach (IGrouping<INode, (INode Node, INode[] With)> group in edits.Where(edit => edit.Node.Parent is not null).GroupBy(edit => edit.Node.Parent!))
        {
            INode parent = group.Key;
            if (parent.ChildNodes.Length <= WideParentThreshold)
            {
                foreach ((INode node, INode[] with) in group)
                {
                    if (with.Length == 0)
                    {
                        parent.RemoveChild(node);
                    }
                    else
                    {
                        ((IChildNode)node).Replace(with);
                    }
                }

                continue;
            }

            Dictionary<INode, INode[]> replacing = group.ToDictionary(edit => edit.Node, edit => edit.With);
            var children = new List<INode>(parent.ChildNodes.Length);
            foreach (INode child in parent.ChildNodes)
            {
                if (replacing.TryGetValue(child, out INode[]? with))
                {
                    children.AddRange(with);
                }
                else
                {
                    children.Add(child);
                }
            }

            SetChildNodes(parent, children);
        }
    }

    /// <summary>移除每個節點。</summary>
    public static void Remove(IEnumerable<INode> nodes) => Replace([.. nodes.Select(node => (node, Array.Empty<INode>()))]);

    /// <summary>把 <paramref name="node"/> 與它之後的兄弟從父節點移出，依原本的順序傳回（已脫離父節點，可以直接加到別處）。</summary>
    public static List<INode> DetachWithFollowing(INode node)
    {
        INode parent = node.Parent ?? throw new InvalidOperationException("The node has no parent.");
        var keep = new List<INode>();
        var detached = new List<INode>();
        bool found = false;
        foreach (INode child in parent.ChildNodes)
        {
            found |= child == node;
            (found ? detached : keep).Add(child);
        }

        SetChildNodes(parent, keep);
        return detached;
    }

    /// <summary>以 <paramref name="children"/> 取代父節點的子節點：先由前往後清空（每次移除的都在第一個位置），再依序加入已脫離的節點。</summary>
    private static void SetChildNodes(INode parent, List<INode> children)
    {
        foreach (INode child in parent.ChildNodes.ToArray())
        {
            parent.RemoveChild(child);
        }

        foreach (INode child in children)
        {
            parent.AppendChild(child);
        }
    }
}
