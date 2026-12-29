using System.Globalization;
using System.Text;
using Vela.Backend.Emission;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitIndex(IndexExpressionSyntax index, Scope scope) =>
        _keptLoop is { } loop && KeptRead(loop, index, scope) is { } kept ? kept : EmitElement(index, scope);

    private ExpressionResult EmitElement(IndexExpressionSyntax index, Scope scope)
    {
        if (scope.Kept(index) is { } found)
        {
            RecordTypes(scope, index.Receiver, index.Index);
            return found;
        }

        var receiver = EmitExpression(index.Receiver, scope);
        var indexValue = EmitExpression(index.Index, scope);
        if (ReferenceEquals(index, _placeTarget) && HasStructs(receiver.Type))
        {
            EnsureAssignable(VelaType.Int, indexValue.Type, index.Index.Span);
            return new ExpressionResult(receiver.Type.TypeArguments[0], $"{receiver.Code}.At({indexValue.Code}, {SourceLocationCode(index)})");
        }

        return receiver.Type.Name switch
        {
            "List" => EmitVectorIndex(index, receiver, indexValue),
            "Array" => EmitArrayIndex(index, receiver, indexValue),
            "HashMap" or "OrderedMap" or "LruCache" or "FrozenMap" => EmitHashMapIndex(index, receiver, indexValue),
            "Slice" or "SmallList" when receiver.Type.TypeArguments.Count == 1 => EmitArrayIndex(index, receiver, indexValue),
            "SortedMap" => EmitSortedMapIndex(index, receiver, indexValue),
            _ => ReportUnsupportedIndex(index, receiver, indexValue)
        };
    }

    private ExpressionResult EmitVectorIndex(IndexExpressionSyntax index, ExpressionResult receiver, ExpressionResult indexValue)
    {
        EnsureAssignable(VelaType.WholeNumber, indexValue.Type, index.Index.Span);
        var elementType = receiver.Type.TypeArguments.Count == 1 ? receiver.Type.TypeArguments[0] : VelaType.Unknown;
        return receiver.View is { } parts ? PartRead(parts, indexValue, index)
            : receiver.Place == ListPlace.Table ? new ExpressionResult(elementType, $"{receiver.Code}.Get({indexValue.Code}, {SourceLocationCode(index)})") { Place = ListPlace.Row }
            : ElementRead(receiver, indexValue, elementType, index);
    }

    private ExpressionResult EmitArrayIndex(IndexExpressionSyntax index, ExpressionResult receiver, ExpressionResult indexValue)
    {
        EnsureAssignable(VelaType.Int, indexValue.Type, index.Index.Span);
        var elementType = receiver.Type.TypeArguments.Count == 1 ? receiver.Type.TypeArguments[0] : VelaType.Unknown;
        return ElementRead(receiver, indexValue, elementType, index);
    }

    private ExpressionResult EmitHashMapIndex(IndexExpressionSyntax index, ExpressionResult receiver, ExpressionResult indexValue)
    {
        if (receiver.Type.TypeArguments.Count != 2)
        {
            return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}[{indexValue.Code}]");
        }

        var keyType = receiver.Type.TypeArguments[0];
        EnsureAssignable(keyType, indexValue.Type, index.Index.Span);
        EnsureHashable(keyType, index.Index.Span);
        return new ExpressionResult(receiver.Type.TypeArguments[1], $"{receiver.Code}.Get({CoerceCode(keyType, indexValue, index.Index)}, {SourceLocationCode(index)})");
    }

    private ExpressionResult EmitSortedMapIndex(IndexExpressionSyntax index, ExpressionResult receiver, ExpressionResult indexValue)
    {
        if (receiver.Type.TypeArguments.Count != 2)
        {
            return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}[{indexValue.Code}]");
        }

        var keyType = receiver.Type.TypeArguments[0];
        EnsureAssignable(keyType, indexValue.Type, index.Index.Span);
        EnsureOrdered(keyType, index.Index.Span);
        return new ExpressionResult(receiver.Type.TypeArguments[1], $"{receiver.Code}.Get({CoerceCode(keyType, indexValue, index.Index)}, {SourceLocationCode(index)})");
    }

    private ExpressionResult ReportUnsupportedIndex(IndexExpressionSyntax index, ExpressionResult receiver, ExpressionResult indexValue)
    {
        ReportMissingMember(receiver.Type, index.Span, $"Type '{receiver.Type}' does not support indexing.", "Use Vector or HashMap indexing, or call a supported collection method.");
        return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}[{indexValue.Code}]");
    }
    private ExpressionResult EmitCollectionMethodCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, Scope scope, ExpressionResult? knownReceiver = null)
    {
        if (call.TypeArguments.Count != 0)
        {
            Report("VEL3006", call.Span, "Collection methods do not accept explicit type arguments.");
        }

        var receiver = knownReceiver ?? EmitExpression(member.Receiver, scope);
        if (scope.Kept(call) is null && EmitMapSum(call, member, receiver, scope) is { } sum)
        {
            return sum;
        }

        var arguments = call.Arguments.Select((argument, index) => EmitExpression(argument.Expression, scope, ExpectedArgument(receiver.Type, member.Member.Text, index))).ToArray();
        return receiver.Type.Name switch
        {
            "List" when receiver.Type.TypeArguments.Count == 1 => EmitVectorMethod(call, receiver, member.Member, arguments),
            "HashMap" when receiver.Type.TypeArguments.Count == 2 => EmitHashMapMethod(call, receiver, member.Member, arguments, scope),
            "HashSet" when receiver.Type.TypeArguments.Count == 1 => EmitHashSetMethod(call, receiver, member.Member, arguments),
            "Queue" when receiver.Type.TypeArguments.Count == 1 => EmitQueueMethod(call, receiver, member.Member, arguments),
            "Stack" when receiver.Type.TypeArguments.Count == 1 => EmitStackMethod(call, receiver, member.Member, arguments),
            "RingBuffer" when receiver.Type.TypeArguments.Count == 1 => EmitRingBufferMethod(call, receiver, member.Member, arguments),
            "BitSet" => EmitBitSetMethod(call, receiver, member.Member, arguments),
            "SortedMap" when receiver.Type.TypeArguments.Count == 2 => EmitSortedMapMethod(call, receiver, member.Member, arguments),
            "SortedSet" when receiver.Type.TypeArguments.Count == 1 => EmitSortedSetMethod(call, receiver, member.Member, arguments),
            "Deque" when receiver.Type.TypeArguments.Count == 1 => EmitDequeMethod(call, receiver, member.Member, arguments),
            "PriorityQueue" when receiver.Type.TypeArguments.Count == 1 => EmitPriorityQueueMethod(call, receiver, member.Member, arguments),
            "LinkedList" when receiver.Type.TypeArguments.Count == 1 => EmitLinkedListMethod(call, receiver, member.Member, arguments),
            "Channel" when receiver.Type.TypeArguments.Count == 1 => EmitChannelMethod(call, receiver, member.Member, arguments),
            "GrpcStream" when receiver.Type.TypeArguments.Count == 2 => EmitGrpcStreamMethod(call, receiver, member.Member, arguments),
            "View" => EmitViewMethod(call, receiver, member.Member, arguments),
            "AppContext" when receiver.Type.TypeArguments.Count == 1 => EmitAppContextMethod(call, receiver, member.Member, arguments),
            "AppTest" when receiver.Type.TypeArguments.Count == 2 => EmitAppTestMethod(call, receiver, member.Member, arguments),
            "OrderedMap" when receiver.Type.TypeArguments.Count == 2 => EmitOrderedMapMethod(call, receiver, member.Member, arguments),
            "MultiMap" when receiver.Type.TypeArguments.Count == 2 => EmitMultiMapMethod(call, receiver, member.Member, arguments),
            "LruCache" when receiver.Type.TypeArguments.Count == 2 => EmitLruCacheMethod(call, receiver, member.Member, arguments),
            "Trie" when receiver.Type.TypeArguments.Count == 1 => EmitTrieMethod(call, receiver, member.Member, arguments),
            "UnionFind" when receiver.Type.TypeArguments.Count == 1 => EmitUnionFindMethod(call, receiver, member.Member, arguments),
            "Array" when receiver.Type.TypeArguments.Count == 1 => EmitArrayMethod(call, receiver, member.Member, arguments),
            "Option" when receiver.Type.TypeArguments.Count == 1 => EmitFallbackMethod(call, receiver, member.Member, arguments),
            "Result" when receiver.Type.TypeArguments.Count == 2 => EmitFallbackMethod(call, receiver, member.Member, arguments),
            "TextBuilder" => EmitTextBuilderMethod(call, receiver, member.Member, arguments),
            _ when VelaType.StorageArity(receiver.Type.Name) == receiver.Type.TypeArguments.Count =>
                EmitStorageMethod(call, receiver, member.Member, arguments),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member.Member, arguments)
        };
    }

    private ExpressionResult EmitVectorMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "append" => WithoutEmptyList(EmitCollectionOperation(call, receiver, member, "Append", VelaType.Unit, arguments, [element]), receiver, arguments),
            "copy" => EmitCollectionOperation(call, receiver, member, "Copy", receiver.Type, arguments, []),
            "insert" => EmitLocatedOperation(call, receiver, member, "Insert", VelaType.Unit, arguments, [VelaType.Int, element]),
            "remove_at" => EmitLocatedOperation(call, receiver, member, "RemoveAt", element, arguments, [VelaType.Int]),
            "pop" => EmitCollectionOperation(call, receiver, member, "Pop", new VelaType("Option", [element]), arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => EmitSequenceMethod(call, receiver, member, arguments, element)
        };
    }

    /// <summary>Emits an operation whose last parameter is the source location, which a failure then names.</summary>
    private ExpressionResult EmitLocatedOperation(
        CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, string name, VelaType result, ExpressionResult[] arguments, VelaType[] parameters) =>
        WithSourceLocation(EmitCollectionOperation(call, receiver, member, name, result, arguments, parameters), call);

    private ExpressionResult EmitHashMapMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments, Scope scope)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        EnsureHashable(key, member.Span);
        return member.Text switch
        {
            "set" when arguments is [_, var added] && IsAssignable(value, added.Type) && scope.Kept(call) is { } found =>
                EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, [arguments[0], Keep(found, value, added, call.Arguments[1])], [key, value]),
            "set" => EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, arguments, [key, value]),
            "try_get" => EmitCollectionOperation(call, receiver, member, "TryGet", new VelaType("Option", [value]), arguments, [key]),
            "contains" when arguments is [{ Type.IsUnknown: false } searched] && IsAssignable(key, searched.Type) && _mapSearches.TryGetValue(call, out var search)
                && _diagnostics.Items.Count == search.Diagnostics =>
                WithFoundValue(EmitCollectionOperation(call, receiver, member, "TryFind", VelaType.Bool, arguments, [key]), search),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [key]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [key]),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => EmitMapMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitHashSetMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        EnsureHashable(element, member.Span);
        return member.Text switch
        {
            "add" => EmitCollectionOperation(call, receiver, member, "Add", VelaType.Bool, arguments, [element]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [element]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [element]),
            "union" => EmitCollectionOperation(call, receiver, member, "Union", receiver.Type, arguments, [receiver.Type]),
            "intersect" => EmitCollectionOperation(call, receiver, member, "Intersect", receiver.Type, arguments, [receiver.Type]),
            "except" => EmitCollectionOperation(call, receiver, member, "Except", receiver.Type, arguments, [receiver.Type]),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitQueueMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "enqueue" => EmitCollectionOperation(call, receiver, member, "Enqueue", VelaType.Unit, arguments, [element]),
            "dequeue" => EmitCollectionOperation(call, receiver, member, "Dequeue", new VelaType("Option", [element]), arguments, []),
            "peek" => EmitCollectionOperation(call, receiver, member, "Peek", new VelaType("Option", [element]), arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitStackMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "push" => EmitCollectionOperation(call, receiver, member, "Push", VelaType.Unit, arguments, [element]),
            "pop" => EmitCollectionOperation(call, receiver, member, "Pop", new VelaType("Option", [element]), arguments, []),
            "peek" => EmitCollectionOperation(call, receiver, member, "Peek", new VelaType("Option", [element]), arguments, []),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitRingBufferMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "try_enqueue" => EmitCollectionOperation(call, receiver, member, "TryEnqueue", VelaType.Bool, arguments, [element]),
            "dequeue" => EmitCollectionOperation(call, receiver, member, "Dequeue", new VelaType("Option", [element]), arguments, []),
            "peek" => EmitCollectionOperation(call, receiver, member, "Peek", new VelaType("Option", [element]), arguments, []),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitSortedMapMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        EnsureOrdered(key, member.Span);
        return member.Text switch
        {
            "set" => EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, arguments, [key, value]),
            "try_get" => EmitCollectionOperation(call, receiver, member, "TryGet", new VelaType("Option", [value]), arguments, [key]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [key]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [key]),
            "first_key" => EmitCollectionOperation(call, receiver, member, "FirstKey", new VelaType("Option", [key]), arguments, []),
            "last_key" => EmitCollectionOperation(call, receiver, member, "LastKey", new VelaType("Option", [key]), arguments, []),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => EmitMapMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitSortedSetMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        EnsureOrdered(element, member.Span);
        return member.Text switch
        {
            "add" => EmitCollectionOperation(call, receiver, member, "Add", VelaType.Bool, arguments, [element]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [element]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [element]),
            "first" => EmitCollectionOperation(call, receiver, member, "First", new VelaType("Option", [element]), arguments, []),
            "last" => EmitCollectionOperation(call, receiver, member, "Last", new VelaType("Option", [element]), arguments, []),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitDequeMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "push_front" => EmitCollectionOperation(call, receiver, member, "PushFront", VelaType.Unit, arguments, [element]),
            "push_back" => EmitCollectionOperation(call, receiver, member, "PushBack", VelaType.Unit, arguments, [element]),
            "pop_front" => EmitCollectionOperation(call, receiver, member, "PopFront", new VelaType("Option", [element]), arguments, []),
            "pop_back" => EmitCollectionOperation(call, receiver, member, "PopBack", new VelaType("Option", [element]), arguments, []),
            "peek_front" => EmitCollectionOperation(call, receiver, member, "PeekFront", new VelaType("Option", [element]), arguments, []),
            "peek_back" => EmitCollectionOperation(call, receiver, member, "PeekBack", new VelaType("Option", [element]), arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitPriorityQueueMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        EnsureOrdered(element, member.Span);
        return member.Text switch
        {
            "push" => EmitCollectionOperation(call, receiver, member, "Push", VelaType.Unit, arguments, [element]),
            "pop" => EmitCollectionOperation(call, receiver, member, "Pop", new VelaType("Option", [element]), arguments, []),
            "peek" => EmitCollectionOperation(call, receiver, member, "Peek", new VelaType("Option", [element]), arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitLinkedListMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "push_front" => EmitCollectionOperation(call, receiver, member, "PushFront", VelaType.Unit, arguments, [element]),
            "push_back" => EmitCollectionOperation(call, receiver, member, "PushBack", VelaType.Unit, arguments, [element]),
            "pop_front" => EmitCollectionOperation(call, receiver, member, "PopFront", new VelaType("Option", [element]), arguments, []),
            "pop_back" => EmitCollectionOperation(call, receiver, member, "PopBack", new VelaType("Option", [element]), arguments, []),
            "peek_front" => EmitCollectionOperation(call, receiver, member, "PeekFront", new VelaType("Option", [element]), arguments, []),
            "peek_back" => EmitCollectionOperation(call, receiver, member, "PeekBack", new VelaType("Option", [element]), arguments, []),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [element]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [element]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitChannelMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "try_send" => EmitCollectionOperation(call, receiver, member, "TrySend", VelaType.Bool, arguments, [element]),
            "try_receive" => EmitCollectionOperation(call, receiver, member, "TryReceive", new VelaType("Option", [element]), arguments, []),
            "close" => EmitCollectionOperation(call, receiver, member, "Close", VelaType.Unit, arguments, []),
            "send_async" => EmitChannelAsyncOperation(call, receiver, member, "SendAsync", new VelaType("Future", [VelaType.Unit]), arguments, [element, VelaType.Cancellation]),
            "receive_async" => EmitChannelAsyncOperation(call, receiver, member, "ReceiveAsync", new VelaType("Future", [element]), arguments, [VelaType.Cancellation]),
            "next_async" => EmitChannelAsyncOperation(call, receiver, member, "NextAsync", new VelaType("Future", [new VelaType("Option", [element])]), arguments, [VelaType.Cancellation]),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitOrderedMapMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        EnsureHashable(key, member.Span);
        return member.Text switch
        {
            "set" => EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, arguments, [key, value]),
            "try_get" => EmitCollectionOperation(call, receiver, member, "TryGet", new VelaType("Option", [value]), arguments, [key]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [key]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [key]),
            "first_key" => EmitCollectionOperation(call, receiver, member, "FirstKey", new VelaType("Option", [key]), arguments, []),
            "last_key" => EmitCollectionOperation(call, receiver, member, "LastKey", new VelaType("Option", [key]), arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => EmitMapMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitMultiMapMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        EnsureHashable(key, member.Span);
        return member.Text switch
        {
            "add" => EmitCollectionOperation(call, receiver, member, "Add", VelaType.Unit, arguments, [key, value]),
            "get_all" => EmitCollectionOperation(call, receiver, member, "GetAll", new VelaType("List", [value]), arguments, [key]),
            "contains_key" => EmitCollectionOperation(call, receiver, member, "ContainsKey", VelaType.Bool, arguments, [key]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [key, value]),
            "remove_one" => EmitCollectionOperation(call, receiver, member, "RemoveOne", VelaType.Bool, arguments, [key, value]),
            "remove_all" => EmitCollectionOperation(call, receiver, member, "RemoveAll", VelaType.Bool, arguments, [key]),
            "keys" => EmitCollectionOperation(call, receiver, member, "Keys", new VelaType("List", [key]), arguments, []),
            "value_count" => EmitCollectionOperation(call, receiver, member, "ValueCount", VelaType.WholeNumber, arguments, []),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitLruCacheMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var key = receiver.Type.TypeArguments[0];
        var value = receiver.Type.TypeArguments[1];
        EnsureHashable(key, member.Span);
        return member.Text switch
        {
            "set" => EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, arguments, [key, value]),
            "try_get" => EmitCollectionOperation(call, receiver, member, "TryGet", new VelaType("Option", [value]), arguments, [key]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [key]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [key]),
            "reserve" => EmitCollectionOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, [VelaType.WholeNumber]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitTrieMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var value = receiver.Type.TypeArguments[0];
        return member.Text switch
        {
            "set" => EmitCollectionOperation(call, receiver, member, "Set", VelaType.Unit, arguments, [VelaType.Text, value]),
            "try_get" => EmitCollectionOperation(call, receiver, member, "TryGet", new VelaType("Option", [value]), arguments, [VelaType.Text]),
            "contains" => EmitCollectionOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, [VelaType.Text]),
            "remove" => EmitCollectionOperation(call, receiver, member, "Remove", VelaType.Bool, arguments, [VelaType.Text]),
            "keys_with_prefix" => EmitCollectionOperation(call, receiver, member, "KeysWithPrefix", new VelaType("List", [VelaType.Text]), arguments, [VelaType.Text]),
            "longest_prefix" => EmitCollectionOperation(call, receiver, member, "LongestPrefix", new VelaType("Option", [VelaType.Text]), arguments, [VelaType.Text]),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitUnionFindMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var element = receiver.Type.TypeArguments[0];
        EnsureHashable(element, member.Span);
        return member.Text switch
        {
            "make_set" => EmitCollectionOperation(call, receiver, member, "MakeSet", VelaType.Bool, arguments, [element]),
            "find" => EmitCollectionOperation(call, receiver, member, "Find", new VelaType("Option", [element]), arguments, [element]),
            "union" => EmitCollectionOperation(call, receiver, member, "Union", VelaType.Bool, arguments, [element, element]),
            "connected" => EmitCollectionOperation(call, receiver, member, "Connected", VelaType.Bool, arguments, [element, element]),
            "set_count" => EmitCollectionOperation(call, receiver, member, "SetCount", VelaType.WholeNumber, arguments, []),
            "clear" => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    /// <summary>Channel async operations also receive the call-site location so cancellation and closed-channel failures stay source-aware.</summary>
    private ExpressionResult EmitChannelAsyncOperation(
        CallExpressionSyntax call,
        ExpressionResult receiver,
        SyntaxToken member,
        string runtimeMember,
        VelaType returnType,
        ExpressionResult[] arguments,
        IReadOnlyList<VelaType> parameterTypes)
    {
        if (arguments.Length != parameterTypes.Count)
        {
            Report("VEL3006", call.Span, $"Method '{member.Text}' expects {parameterTypes.Count} argument(s), but received {arguments.Length}.");
        }

        var codes = new List<string>(parameterTypes.Count + 1);
        for (var index = 0; index < Math.Min(arguments.Length, parameterTypes.Count); index++)
        {
            EnsureAssignable(parameterTypes[index], arguments[index].Type, call.Arguments[index].Span);
            codes.Add(CoerceCode(parameterTypes[index], arguments[index], call.Arguments[index]));
        }

        codes.Add(SourceLocationCode(call));
        return new ExpressionResult(returnType, $"{receiver.Code}.{runtimeMember}({string.Join(", ", codes)})");
    }

    private ExpressionResult EmitBitSetMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        return member.Text switch
        {
            "set" => EmitBitSetOperation(call, receiver, member, "Set", VelaType.Unit, arguments, expectsIndex: true),
            "clear" when arguments.Length == 0 => EmitCollectionOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, []),
            "clear" => EmitBitSetOperation(call, receiver, member, "Clear", VelaType.Unit, arguments, expectsIndex: true),
            "contains" => EmitBitSetOperation(call, receiver, member, "Contains", VelaType.Bool, arguments, expectsIndex: true),
            "reserve" => EmitBitSetOperation(call, receiver, member, "Reserve", VelaType.Unit, arguments, expectsIndex: false),
            _ => ReportUnsupportedCollectionMethod(call, receiver, member, arguments)
        };
    }

    private ExpressionResult EmitBitSetOperation(
        CallExpressionSyntax call,
        ExpressionResult receiver,
        SyntaxToken member,
        string runtimeMember,
        VelaType returnType,
        ExpressionResult[] arguments,
        bool expectsIndex)
    {
        if (arguments.Length != 1)
        {
            var kind = expectsIndex ? "index" : "capacity";
            Report("VEL3006", call.Span, $"Method '{member.Text}' expects exactly one Int {kind} argument.");
        }

        if (arguments.Length > 0)
        {
            EnsureAssignable(VelaType.WholeNumber, arguments[0].Type, call.Arguments[0].Span);
        }

        // The argument is already checked to be an Int; index operations report bounds failures as Vela errors.
        var argumentCode = arguments.Length == 0 ? "0" : arguments[0].Code;
        var location = expectsIndex ? ", " + SourceLocationCode(call) : string.Empty;
        return new ExpressionResult(returnType, $"{receiver.Code}.{runtimeMember}({argumentCode}{location})");
    }

    private ExpressionResult EmitCollectionOperation(
        CallExpressionSyntax call,
        ExpressionResult receiver,
        SyntaxToken member,
        string runtimeMember,
        VelaType returnType,
        ExpressionResult[] arguments,
        VelaType[] parameterTypes)
    {
        if (arguments.Length != parameterTypes.Length)
        {
            Report("VEL3006", call.Span, $"Method '{member.Text}' expects {parameterTypes.Length} argument(s), but received {arguments.Length}.");
        }

        for (var index = 0; index < Math.Min(arguments.Length, parameterTypes.Length); index++)
        {
            EnsureAssignable(parameterTypes[index], arguments[index].Type, call.Arguments[index].Span);
        }

        var argumentsCode = arguments.Select((argument, index) => index < parameterTypes.Length
            ? CoerceCode(parameterTypes[index], argument, call.Arguments[index])
            : argument.Code);
        return new ExpressionResult(returnType, $"{receiver.Code}.{runtimeMember}({string.Join(", ", argumentsCode)})");
    }

    private ExpressionResult ReportUnsupportedCollectionMethod(CallExpressionSyntax call, ExpressionResult receiver, SyntaxToken member, ExpressionResult[] arguments)
    {
        var isProperty = member.Text switch
        {
            "count" or "is_empty" => HasCountProperty(receiver.Type),
            "capacity" => HasCapacityProperty(receiver.Type),
            "length" => receiver.Type.Name is "Array" or "TextBuilder",
            "has_value" => receiver.Type.IsOptional,
            "is_ok" => receiver.Type.Name == "Result",
            _ => false
        };
        ReportMissingMember(receiver.Type, member.Span, $"Type '{receiver.Type}' does not contain method '{member.Text}'.",
            isProperty ? $"'{member.Text}' is a value. Write it without parentheses." : "Use a supported collection operation or correct the method name.");
        return new ExpressionResult(VelaType.Unknown, $"{receiver.Code}.{EscapeIdentifier(member.Text)}({string.Join(", ", arguments.Select(static argument => argument.Code))})");
    }

    private ExpressionResult EmitCollectionConstruction(CallExpressionSyntax call, string name, ExpressionResult[] arguments, VelaType[] explicitTypes)
    {
        return name switch
        {
            "List" or "Vector" => EmitGenericCollectionConstruction(call, name, "VelaVector", "List", 1, arguments, explicitTypes, capacityRequired: false),
            "HashMap" => EmitGenericCollectionConstruction(call, name, "VelaHashMap", "HashMap", 2, arguments, explicitTypes, capacityRequired: false),
            "HashSet" => EmitGenericCollectionConstruction(call, name, "VelaHashSet", "HashSet", 1, arguments, explicitTypes, capacityRequired: false),
            "Queue" => EmitGenericCollectionConstruction(call, name, "VelaQueue", "Queue", 1, arguments, explicitTypes, capacityRequired: false),
            "Stack" => EmitGenericCollectionConstruction(call, name, "VelaStack", "Stack", 1, arguments, explicitTypes, capacityRequired: false),
            "RingBuffer" => EmitGenericCollectionConstruction(call, name, "RingBuffer", "RingBuffer", 1, arguments, explicitTypes, capacityRequired: true),
            "Array" => EmitGenericCollectionConstruction(call, name, "VelaArray", "Array", 1, arguments, explicitTypes, capacityRequired: true),
            "BitSet" => EmitBitSetConstruction(call, arguments, explicitTypes),
            "SortedMap" => EmitGenericCollectionConstruction(call, name, "VelaSortedMap", "SortedMap", 2, arguments, explicitTypes, capacityRequired: false, capacitySupported: false),
            "SortedSet" => EmitGenericCollectionConstruction(call, name, "VelaSortedSet", "SortedSet", 1, arguments, explicitTypes, capacityRequired: false, capacitySupported: false),
            "Deque" => EmitGenericCollectionConstruction(call, name, "VelaDeque", "Deque", 1, arguments, explicitTypes, capacityRequired: false),
            "PriorityQueue" => EmitGenericCollectionConstruction(call, name, "VelaPriorityQueue", "PriorityQueue", 1, arguments, explicitTypes, capacityRequired: false),
            "LinkedList" => EmitGenericCollectionConstruction(call, name, "VelaLinkedList", "LinkedList", 1, arguments, explicitTypes, capacityRequired: false, capacitySupported: false),
            "Channel" => EmitGenericCollectionConstruction(call, name, "VelaChannel", "Channel", 1, arguments, explicitTypes, capacityRequired: false),
            "OrderedMap" => EmitGenericCollectionConstruction(call, name, "VelaOrderedMap", "OrderedMap", 2, arguments, explicitTypes, capacityRequired: false),
            "MultiMap" => EmitGenericCollectionConstruction(call, name, "VelaMultiMap", "MultiMap", 2, arguments, explicitTypes, capacityRequired: false),
            "LruCache" => EmitGenericCollectionConstruction(call, name, "VelaLruCache", "LruCache", 2, arguments, explicitTypes, capacityRequired: true),
            "Trie" => EmitGenericCollectionConstruction(call, name, "VelaTrie", "Trie", 1, arguments, explicitTypes, capacityRequired: false, capacitySupported: false),
            "UnionFind" => EmitGenericCollectionConstruction(call, name, "VelaUnionFind", "UnionFind", 1, arguments, explicitTypes, capacityRequired: false, capacitySupported: false),
            _ => throw new InvalidOperationException($"Unsupported collection constructor '{name}'.")
        };
    }

    private ExpressionResult EmitGenericCollectionConstruction(
        CallExpressionSyntax call,
        string sourceName,
        string runtimeName,
        string canonicalName,
        int expectedTypeArgumentCount,
        ExpressionResult[] arguments,
        VelaType[] explicitTypes,
        bool capacityRequired,
        bool capacitySupported = true)
    {
        var typeArguments = ValidateCollectionTypeArguments(call, sourceName, explicitTypes, expectedTypeArgumentCount);
        if (canonicalName is "HashMap" or "HashSet" or "OrderedMap" or "MultiMap" or "LruCache" or "UnionFind")
        {
            EnsureHashable(typeArguments[0], call.Span);
            PrepareTupleKeys(typeArguments[0]);
        }

        if (canonicalName is "SortedMap" or "SortedSet" or "PriorityQueue")
        {
            EnsureOrdered(typeArguments[0], call.Span);
        }

        if (!capacitySupported)
        {
            if (arguments.Length != 0)
            {
                Report("VEL3006", call.Span, $"Collection '{sourceName}' does not accept constructor arguments.");
            }

            return new ExpressionResult(new VelaType(canonicalName, typeArguments), $"new {runtimeName}<{string.Join(", ", typeArguments.Select(CSharpType))}>()");
        }

        ValidateCapacityConstructorArguments(call, sourceName, arguments, capacityRequired);
        if (_options.AllocationBudget is not null && canonicalName is "Array" or "List"
            && arguments is [var size] && size.Type.IsSameAs(VelaType.Int) && RangeOf(size) is var bounds && bounds.Min == bounds.Max)
        {
            CheckAllocation(call, typeArguments[0], bounds.Min);
        }

        var capacity = arguments.Length == 0 ? string.Empty : CapacityCode(call, arguments[0], canonicalName is "RingBuffer" or "LruCache" ? 1 : 0);
        var genericSuffix = $"<{string.Join(", ", typeArguments.Select(CSharpType))}>";
        return new ExpressionResult(new VelaType(canonicalName, typeArguments), $"new {runtimeName}{genericSuffix}({capacity})")
        {
            FixedLength = canonicalName == "Array" && arguments is [{ IntConstant: >= 0 and var length }] ? length : null
        };
    }

    private ExpressionResult EmitBitSetConstruction(CallExpressionSyntax call, ExpressionResult[] arguments, VelaType[] explicitTypes)
    {
        _ = ValidateCollectionTypeArguments(call, "BitSet", explicitTypes, 0);
        ValidateCapacityConstructorArguments(call, "BitSet", arguments, capacityRequired: true);
        var capacity = arguments.Length == 0 ? "0" : CapacityCode(call, arguments[0], 0);
        return new ExpressionResult(new VelaType("BitSet"), $"new BitSet({capacity})");
    }

    /// <summary>Checks a capacity that is only known when the program runs.</summary>
    private string CapacityCode(CallExpressionSyntax call, ExpressionResult capacity, int minimum) =>
        TryGetIntegerConstant(call.Arguments[0].Expression, out var value) && value is >= 0 and <= int.MaxValue
            ? value.ToString(CultureInfo.InvariantCulture)
            : $"global::Vela.Runtime.Contract.Capacity({capacity.Code}, {minimum.ToString(CultureInfo.InvariantCulture)}, {SourceLocationCode(call)})";

    private VelaType[] ValidateCollectionTypeArguments(CallExpressionSyntax call, string name, VelaType[] explicitTypes, int expectedCount)
    {
        if (explicitTypes.Length != expectedCount)
        {
            Report("VEL3006", call.Span, $"Collection '{name}' expects {expectedCount} type argument(s), but received {explicitTypes.Length}.", "Supply explicit type arguments for the collection element or key and value types.");
        }

        return Enumerable.Range(0, expectedCount)
            .Select(index => index < explicitTypes.Length ? explicitTypes[index] : VelaType.Unknown)
            .ToArray();
    }

    private void ValidateCapacityConstructorArguments(CallExpressionSyntax call, string name, ExpressionResult[] arguments, bool capacityRequired)
    {
        var minimum = capacityRequired ? 1 : 0;
        if (arguments.Length < minimum || arguments.Length > 1)
        {
            var expected = capacityRequired ? "exactly one" : "zero or one";
            Report("VEL3006", call.Span, $"Collection '{name}' expects {expected} Int capacity argument.");
        }

        if (arguments.Length > 0)
        {
            EnsureAssignable(VelaType.WholeNumber, arguments[0].Type, call.Arguments[0].Span);
            if (TryGetIntegerConstant(call.Arguments[0].Expression, out var capacity))
            {
                if (capacity < 0)
                {
                    Report("VEL3006", call.Arguments[0].Span, $"Collection '{name}' capacity cannot be negative.", "Use zero or a positive Int capacity.");
                }
                else if (name is "RingBuffer" or "LruCache" && capacity == 0)
                {
                    Report("VEL3006", call.Arguments[0].Span, $"{name} capacity must be positive.", "Use an Int capacity greater than zero.");
                }
            }
        }
    }

    private static bool TryGetIntegerConstant(ExpressionSyntax expression, out long value)
    {
        if (expression is LiteralExpressionSyntax { LiteralToken.Kind: TokenKind.IntegerLiteral, LiteralToken.Value: long integer })
        {
            value = integer;
            return true;
        }

        if (expression is UnaryExpressionSyntax
            {
                OperatorToken.Kind: TokenKind.Minus,
                Operand: LiteralExpressionSyntax { LiteralToken.Kind: TokenKind.IntegerLiteral, LiteralToken.Value: long negativeInteger }
            })
        {
            value = -negativeInteger;
            return true;
        }

        value = default;
        return false;
    }
    private ExpressionResult EmitList(ListExpressionSyntax list, Scope scope, VelaType? expected)
    {
        if (list.Elements.Count == 0)
        {
            return new ExpressionResult(VelaType.EmptyList, "null");
        }

        var expectedElement = expected is { Name: "List", TypeArguments: [var argument] } ? argument : null;
        var elements = list.Elements.Select(element => EmitExpression(element, scope, expectedElement)).ToArray();
        var elementType = expectedElement is not null && elements.All(element => IsAssignable(expectedElement, element.Type))
            ? expectedElement
            : InferElementType(list, elements);
        return new ExpressionResult(
            new VelaType("List", [elementType]),
            $"new VelaVector<{CSharpType(elementType)}>(new {CSharpType(elementType)}[] {{ {string.Join(", ", elements.Select((element, index) => CoerceCode(elementType, element, list.Elements[index])))} }})");
    }

    /// <summary>Returns the type of the first element that has one. The other elements must convert to it.</summary>
    private VelaType InferElementType(ListExpressionSyntax list, ExpressionResult[] elements)
    {
        var first = Array.FindIndex(elements, static element => !IsUntyped(element.Type));
        if (first < 0 || elements[first].Type.IsSameAs(VelaType.Unit))
        {
            var unknown = Math.Max(first, 0);
            _ = RequireValue(elements[unknown], list.Elements[unknown]);
            return VelaType.Unknown;
        }

        var type = elements[first].Type;
        for (var index = 0; index < elements.Length; index++)
        {
            type = UnifyViews(type, elements[index].Type);
            EnsureAssignable(type, elements[index].Type, list.Elements[index].Span);
        }

        return type;
    }

    private VelaType GetIterationElementType(VelaType collectionType, TextSpan span)
    {
        if (collectionType.Name == "Trie" && collectionType.TypeArguments.Count == 1)
        {
            return new VelaType("Tuple", [VelaType.Text, collectionType.TypeArguments[0]]);
        }

        if (collectionType.Name is "List" or "Array" or "HashSet" or "Queue" or "Stack" or "RingBuffer" or "SortedSet" or "Deque" or "PriorityQueue" or "LinkedList" or "UnionFind"
            && collectionType.TypeArguments.Count == 1)
        {
            return collectionType.TypeArguments[0];
        }

        if (collectionType.Name is "HashMap" or "SortedMap" or "OrderedMap" or "MultiMap" or "LruCache" && collectionType.TypeArguments.Count == 2)
        {
            // Map entries iterate as (key, value) tuples, so 'for entry in map' and 'for (k, v) in map' share one path.
            return new VelaType("Tuple", collectionType.TypeArguments);
        }

        if (collectionType.Name == "BitSet")
        {
            // A bit set iterates the indexes of its set bits in ascending order.
            return VelaType.Int;
        }

        if (collectionType.IsUnknown)
        {
            return VelaType.Unknown;
        }

        Report("VEL3006", span, $"Type '{collectionType}' cannot be iterated.", "Use Vector, HashSet, SortedSet, Queue, Stack, RingBuffer, Deque, LinkedList, PriorityQueue, HashMap, SortedMap, or BitSet in a for loop.");
        return VelaType.Unknown;
    }

    private static bool HasCountProperty(VelaType type) => VelaType.StorageArity(type.Name) >= 0 || type.Name is "List" or "HashMap" or "HashSet" or "Queue" or "Stack" or "RingBuffer" or "SortedMap" or "SortedSet" or "Deque" or "PriorityQueue" or "LinkedList" or "Channel" or "OrderedMap" or "MultiMap" or "LruCache" or "Trie" or "UnionFind";

    private static bool HasCapacityProperty(VelaType type) => type.Name is "List" or "Queue" or "RingBuffer" or "BitSet" or "Deque" or "PriorityQueue" or "LruCache";

    private static bool IsCollectionConstructor(string name) => name is "List" or "Vector" or "Array" or "HashMap" or "HashSet" or "Queue" or "Stack" or "RingBuffer" or "BitSet" or "SortedMap" or "SortedSet" or "Deque" or "PriorityQueue" or "LinkedList" or "Channel" or "OrderedMap" or "MultiMap" or "LruCache" or "Trie" or "UnionFind";
}
