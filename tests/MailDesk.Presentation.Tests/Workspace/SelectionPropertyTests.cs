using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Workspace;

/// <summary>
/// 以固定種子的隨機操作序列檢查選取模型：任意順序的選取操作、清單變動與檢視切換之後，
/// 不變條件都成立，而且每一種操作的結果符合它的規則。失敗訊息包含種子與步驟，可以重現。
/// </summary>
public sealed class SelectionPropertyTests
{
    private const int Seeds = 200;
    private const int Steps = 250;

    private static readonly MailboxView Other = new(MailboxViewKind.Starred);

    [Fact]
    public void Random_operations_and_list_changes_keep_every_invariant()
    {
        for (int seed = 1; seed <= Seeds; seed++)
        {
            new Run(seed).Execute();
        }
    }

    private sealed class Run(int seed)
    {
        private readonly Random _random = new(seed);
        private readonly WorkspaceContext _workspace = new(Inbox);
        private List<ThreadId> _otherViewItems = [];
        private long _nextId = 1;
        private int _step;
        private string _operation = "start";

        public void Execute()
        {
            _workspace.SetItems(NewIds(_random.Next(0, 12)), []);
            for (_step = 1; _step <= Steps; _step++)
            {
                Snapshot before = Capture();
                int choice = _random.Next(100);
                if (choice < 55)
                {
                    SelectionOperation(before);
                }
                else if (choice < 95)
                {
                    ListChange(before);
                }
                else
                {
                    SwitchAway();
                }

                CheckInvariants();
            }
        }

        private void SelectionOperation(Snapshot before)
        {
            ThreadId target = PickTarget();
            switch (_random.Next(17))
            {
                case 0:
                    _operation = $"Click({target.Value})";
                    _workspace.Click(target);
                    if (before.Items.Contains(target))
                    {
                        Check(_workspace.SelectedThreads.SequenceEqual([target]), "click selects only the item");
                        Check(_workspace.Anchor == target && _workspace.Lead == target, "click sets anchor and lead");
                    }

                    break;
                case 1:
                    _operation = $"Toggle({target.Value})";
                    _workspace.Toggle(target);
                    if (before.Items.Contains(target))
                    {
                        Check(_workspace.IsSelected(target) != before.Selected.Contains(target), "toggle flips the item");
                        Check(_workspace.Anchor == target && _workspace.Lead == target, "toggle sets anchor and lead");
                    }

                    break;
                case 2:
                    bool add = _random.Next(2) == 0;
                    _operation = $"SelectRange({target.Value}, {add})";
                    _workspace.SelectRange(target, add);
                    if (before.Items.Contains(target))
                    {
                        ThreadId anchor = before.Anchor ?? before.Items[0];
                        int from = before.Items.IndexOf(anchor);
                        int to = before.Items.IndexOf(target);
                        HashSet<ThreadId> range = [.. before.Items.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1)];
                        if (add)
                        {
                            range.UnionWith(before.Selected);
                        }

                        Check(range.SetEquals(_workspace.SelectedThreads), "range covers anchor to item");
                        Check(_workspace.Anchor == anchor && _workspace.Lead == target, "range keeps the anchor and leads at the item");
                    }

                    break;
                case 3:
                    _operation = "SelectNext";
                    _workspace.SelectNext();
                    CheckSingleOrUnchanged(before);
                    break;
                case 4:
                    _operation = "SelectPrevious";
                    _workspace.SelectPrevious();
                    CheckSingleOrUnchanged(before);
                    break;
                case 5:
                    _operation = "ExtendNext";
                    _workspace.ExtendNext();
                    break;
                case 6:
                    _operation = "ExtendPrevious";
                    _workspace.ExtendPrevious();
                    break;
                case 7:
                    _operation = "MoveLeadNext";
                    _workspace.MoveLeadNext();
                    Check(before.Selected.SetEquals(_workspace.SelectedThreads), "moving the lead keeps the selection");
                    break;
                case 8:
                    _operation = "MoveLeadPrevious";
                    _workspace.MoveLeadPrevious();
                    Check(before.Anchor == _workspace.Anchor, "moving the lead keeps the anchor");
                    break;
                case 9:
                    _operation = "ToggleLead";
                    _workspace.ToggleLead();
                    if (before.Lead is { } lead)
                    {
                        Check(_workspace.IsSelected(lead) != before.Selected.Contains(lead), "toggle lead flips the lead");
                        Check(_workspace.Anchor == lead, "toggle lead makes it the anchor");
                    }

                    break;
                case 10:
                    bool extendHome = _random.Next(2) == 0;
                    _operation = $"SelectFirst({extendHome})";
                    _workspace.SelectFirst(extendHome);
                    break;
                case 11:
                    bool extendEnd = _random.Next(2) == 0;
                    _operation = $"SelectLast({extendEnd})";
                    _workspace.SelectLast(extendEnd);
                    break;
                case 12:
                    int page = _random.Next(1, 6);
                    bool extendPage = _random.Next(2) == 0;
                    _operation = $"Page({page}, {extendPage})";
                    if (_random.Next(2) == 0)
                    {
                        _workspace.PageDown(page, extendPage);
                    }
                    else
                    {
                        _workspace.PageUp(page, extendPage);
                    }

                    break;
                case 13:
                    _operation = "SelectAll";
                    _workspace.SelectAll();
                    if (before.Items.Count > 0)
                    {
                        Check(_workspace.SelectedThreads.SequenceEqual(before.Items), "select all selects every loaded item");
                        Check(_workspace.Anchor == before.Items[0], "select all anchors at the first item");
                        Check(_workspace.Lead == (before.Lead ?? before.Items[0]), "select all keeps the lead");
                    }

                    break;
                case 14:
                    _operation = "Collapse";
                    _workspace.CollapseSelection();
                    Check(
                        _workspace.SelectedThreads.SequenceEqual(before.Lead is { } collapsed ? [collapsed] : []),
                        "collapse keeps only the lead");
                    break;
                case 15:
                    _operation = $"ContextClick({target.Value})";
                    _workspace.ContextClick(target);
                    if (before.Selected.Contains(target))
                    {
                        Check(before.Selected.SetEquals(_workspace.SelectedThreads), "right click on a selected item keeps the selection");
                    }

                    break;
                default:
                    _operation = $"Drag({target.Value})";
                    IReadOnlyList<ThreadId> dragged = _workspace.GetDragItems(target);
                    Check(
                        dragged.SequenceEqual(before.Selected.Contains(target) ? _workspace.SelectedThreads : [target]),
                        "drag takes the selection or only the item");
                    Check(before.Selected.SetEquals(_workspace.SelectedThreads), "drag keeps the selection");
                    break;
            }
        }

        private void ListChange(Snapshot before)
        {
            List<ThreadId> items = [.. before.Items];
            switch (_random.Next(4))
            {
                case 0:
                    _operation = "Insert";
                    foreach (ThreadId id in NewIds(_random.Next(1, 4)))
                    {
                        items.Insert(_random.Next(items.Count + 1), id);
                    }

                    ApplyWithoutRemovals(items, before);
                    break;
                case 1:
                    _operation = "Reorder";
                    ApplyWithoutRemovals([.. items.OrderBy(_ => _random.Next())], before);
                    break;
                case 2:
                    _operation = "LoadMore";
                    ApplyWithoutRemovals([.. items, .. NewIds(_random.Next(1, 6))], before);
                    break;
                default:
                    Remove(items, before);
                    break;
            }
        }

        private void ApplyWithoutRemovals(List<ThreadId> items, Snapshot before)
        {
            _workspace.SetItems(items, []);
            Check(before.Selected.SetEquals(_workspace.SelectedThreads), "additions and reordering keep the selection");
            Check(before.Anchor == _workspace.Anchor && before.Lead == _workspace.Lead, "additions and reordering keep anchor and lead");
        }

        private void Remove(List<ThreadId> items, Snapshot before)
        {
            if (items.Count == 0)
            {
                _operation = "Remove(nothing)";
                return;
            }

            RemovalReason reason = _random.Next(2) == 0 ? RemovalReason.LocalAction : RemovalReason.OtherSource;
            // 有時移除整個選取，涵蓋「選取因此變成空的」的情況
            HashSet<ThreadId> removed = _random.Next(3) == 0 && before.Selected.Count > 0
                ? [.. before.Selected]
                : [.. items.Where(_ => _random.Next(4) == 0)];
            if (_random.Next(10) == 0)
            {
                removed.UnionWith(items);
            }

            _operation = $"Remove({reason}, {string.Join(',', removed.Select(id => id.Value))})";
            List<ThreadId> remaining = [.. items.Where(id => !removed.Contains(id))];
            _workspace.SetItems(remaining, [.. removed.Select(id => new ThreadRemoval(id, reason))]);

            HashSet<ThreadId> kept = [.. before.Selected.Where(id => !removed.Contains(id))];
            bool emptied = before.Selected.Count > 0 && kept.Count == 0;
            if (reason == RemovalReason.LocalAction && emptied)
            {
                if (remaining.Count == 0)
                {
                    Check(_workspace.SelectionCount == 0, "an empty list has no selection");
                }
                else
                {
                    ThreadId advanced = Assert.Single(_workspace.SelectedThreads);
                    Check(_workspace.Anchor == advanced && _workspace.Lead == advanced, "the advanced item is anchor and lead");
                    ThreadId firstRemoved = before.Items.First(before.Selected.Contains);
                    int at = before.Items.IndexOf(firstRemoved);
                    ThreadId expected = before.Items.Skip(at + 1).Where(remaining.Contains).Cast<ThreadId?>().FirstOrDefault()
                        ?? before.Items.Take(at).Where(remaining.Contains).Last();
                    Check(advanced == expected, $"selection advances past the first removed item to {expected.Value}");
                }
            }
            else
            {
                Check(kept.SetEquals(_workspace.SelectedThreads), "removal only drops the removed items from the selection");
            }

            if (reason == RemovalReason.OtherSource && before.Retained is null && before.Selected.Count == 1 && emptied)
            {
                Check(
                    _workspace.ReadingTarget == new ReadingTarget(ReadingTargetKind.Retained, before.Selected.Single()),
                    "the displayed thread is retained");
            }
        }

        private void SwitchAway()
        {
            _operation = "SwitchAwayAndBack";
            Snapshot before = Capture();
            _workspace.NavigateTo(Other);
            _otherViewItems = [.. _otherViewItems.Where(_ => _random.Next(3) > 0), .. NewIds(_random.Next(0, 3))];
            _workspace.SetItems(_otherViewItems, []);
            _workspace.NavigateTo(Inbox);

            // 回來時有些項目已不存在
            List<ThreadId> items = [.. before.Items.Where(_ => _random.Next(5) > 0)];
            _workspace.SetItems(items, []);
            Check(
                before.Selected.Where(items.Contains).ToHashSet().SetEquals(_workspace.SelectedThreads),
                "restoring keeps the selected items that still exist");
            Check(
                _workspace.Lead == (before.Lead is { } lead && items.Contains(lead) ? lead : null),
                "restoring keeps the lead when it still exists");
        }

        private void CheckSingleOrUnchanged(Snapshot before)
        {
            bool unchanged = before.Selected.SetEquals(_workspace.SelectedThreads) && before.Lead == _workspace.Lead;
            bool single = _workspace.SelectionCount == 1
                && _workspace.Lead is { } lead
                && _workspace.Anchor == lead
                && _workspace.IsSelected(lead);
            Check(unchanged || single, "an arrow key selects a single adjacent item or changes nothing");
        }

        private void CheckInvariants()
        {
            IReadOnlyList<ThreadId> items = _workspace.Items;
            HashSet<ThreadId> loaded = [.. items];
            IReadOnlyList<ThreadId> selected = _workspace.SelectedThreads;
            Check(selected.All(loaded.Contains), "every selected item is loaded");
            Check(selected.SequenceEqual(items.Where(_workspace.IsSelected)), "selection is reported in list order");
            Check(selected.Count == _workspace.SelectionCount, "the count matches the reported selection");
            Check(_workspace.Anchor is null || loaded.Contains(_workspace.Anchor.Value), "the anchor is loaded");
            Check(_workspace.Lead is null || loaded.Contains(_workspace.Lead.Value), "the lead is loaded");
            Check(_workspace.ScrollAnchor is null || loaded.Contains(_workspace.ScrollAnchor.Value), "the scroll anchor is loaded");

            ReadingTarget reading = _workspace.ReadingTarget;
            if (reading.Kind == ReadingTargetKind.Retained)
            {
                Check(selected.Count == 0 && !loaded.Contains(reading.Thread!.Value), "only a thread that left the view is retained");
            }
            else
            {
                ReadingTargetKind expected = selected.Count switch
                {
                    0 => ReadingTargetKind.None,
                    1 => ReadingTargetKind.Thread,
                    _ => ReadingTargetKind.Batch,
                };
                Check(reading.Kind == expected, "the reading pane is a function of the selection");
                Check(reading.Kind != ReadingTargetKind.Thread || reading.Thread == selected[0], "the reading pane shows the selected thread");
            }
        }

        private Snapshot Capture() => new(
            [.. _workspace.Items],
            [.. _workspace.SelectedThreads],
            _workspace.Anchor,
            _workspace.Lead,
            _workspace.ReadingTarget.Kind == ReadingTargetKind.Retained ? _workspace.ReadingTarget.Thread : null);

        private ThreadId PickTarget()
        {
            IReadOnlyList<ThreadId> items = _workspace.Items;
            return items.Count == 0 || _random.Next(10) == 0 ? new ThreadId(-1) : items[_random.Next(items.Count)];
        }

        private List<ThreadId> NewIds(int count) => [.. Enumerable.Range(0, count).Select(_ => new ThreadId(_nextId++))];

        private void Check(bool condition, string rule)
        {
            if (!condition)
            {
                Assert.Fail($"seed {seed}, step {_step}, after {_operation}: {rule}");
            }
        }
    }

    private sealed record Snapshot(List<ThreadId> Items, HashSet<ThreadId> Selected, ThreadId? Anchor, ThreadId? Lead, ThreadId? Retained);
}
