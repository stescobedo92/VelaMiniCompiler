using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Vela.App.Runtime.Tests;

/// <summary>A host that only keeps what the patches say, and fails on a patch that a real host could not apply.</summary>
internal sealed class FakeScreen
{
    private readonly Dictionary<int, Widget> _widgets = new() { [0] = new Widget(0, 0) };

    internal sealed record Widget(int Id, ViewKind Kind)
    {
        public string Text { get; set; } = "";
        public string Value { get; set; } = "";
        public int Number { get; set; }
        public ViewStyle Style { get; set; }
        public string[] Options { get; set; } = [];
        public Widget? Parent { get; set; }
        public List<Widget> Children { get; } = [];
    }

    public Widget Root => Assert.Single(_widgets[0].Children);

    /// <summary>How many views the last patch created, inserted, and removed.</summary>
    public (int Created, int Inserted, int Removed) Last { get; private set; }

    public void Apply(ReadOnlySpan<byte> patch)
    {
        var (created, inserted, removed) = (0, 0, 0);
        while (!patch.IsEmpty)
        {
            var operation = (PatchOperation)patch[0];
            patch = patch[1..];
            var id = Int(ref patch);
            switch (operation)
            {
                case PatchOperation.Create:
                    _widgets.Add(id, new Widget(id, (ViewKind)patch[0]));
                    patch = patch[1..];
                    created++;
                    break;
                case PatchOperation.Text:
                    _widgets[id].Text = Text(ref patch);
                    break;
                case PatchOperation.Value:
                    _widgets[id].Value = Text(ref patch);
                    break;
                case PatchOperation.Number:
                    _widgets[id].Number = Int(ref patch);
                    break;
                case PatchOperation.Style:
                    _widgets[id].Style = (ViewStyle)Int(ref patch);
                    break;
                case PatchOperation.Options:
                    var options = new string[Int(ref patch)];
                    for (var index = 0; index < options.Length; index++)
                    {
                        options[index] = Text(ref patch);
                    }

                    _widgets[id].Options = options;
                    _widgets[id].Number = -1;
                    break;
                case PatchOperation.Insert:
                    var child = _widgets[Int(ref patch)];
                    Assert.Null(child.Parent);
                    _widgets[id].Children.Insert(Int(ref patch), child);
                    child.Parent = _widgets[id];
                    inserted++;
                    break;
                case PatchOperation.Detach:
                    Detach(_widgets[id]);
                    break;
                case PatchOperation.Remove:
                    Detach(_widgets[id]);
                    Forget(_widgets[id]);
                    removed++;
                    break;
                default:
                    Assert.Fail($"Unknown operation {operation}.");
                    break;
            }
        }

        Last = (created, inserted, removed);
    }

    public int Count => _widgets.Count - 1;

    private static void Detach(Widget widget)
    {
        Assert.True(widget.Parent!.Children.Remove(widget));
        widget.Parent = null;
    }

    private void Forget(Widget widget)
    {
        Assert.True(_widgets.Remove(widget.Id));
        widget.Children.ForEach(Forget);
    }

    private static int Int(ref ReadOnlySpan<byte> patch)
    {
        var value = BinaryPrimitives.ReadInt32LittleEndian(patch);
        patch = patch[4..];
        return value;
    }

    private static string Text(ref ReadOnlySpan<byte> patch)
    {
        var length = Int(ref patch);
        var text = Encoding.UTF8.GetString(patch[..length]);
        patch = patch[length..];
        return text;
    }
}
