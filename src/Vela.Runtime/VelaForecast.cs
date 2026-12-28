using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Chooses between the two versions of a loop. The normal one has a jump for each test. The other one has fewer jumps and more
/// work, so it is faster only when the processor cannot guess how the tests end.
/// </summary>
/// <remarks>
/// <para>
/// A loop starts with the version without jumps and remembers how its tests end in windows of 16 iterations. A test that ends
/// like one of the last four times is easy to guess. After eight windows, the loop goes on with that version when enough of its
/// tests were hard to guess, and looks at eight windows again after 2048 iterations. If not, it uses the normal version, and tries
/// again after it has run 1, 3, 7 and finally 1023 times.
/// </para>
/// <para>
/// The processor also learns a loop of a few thousand iterations that does the same each time. So the tests are easy too when
/// they end like the first ones of the previous time that a window started with the loop.
/// </para>
/// <para>The choice never changes what a program does, so it does not matter when two loops share a forecast.</para>
/// </remarks>
public struct VelaForecast
{
    private const int Window = 16;
    private const int Windows = 8;
    private const int Stretch = 2048;
    private const int LongestRest = 1023;

    // A loop that runs a few iterations each time gains little, and starting it has a cost too.
    private const int StartCost = 3;

    // A processor does not learn a loop with more iterations than these stretches have.
    private const int LearnedStretches = 3;

    // The normal version is in use below this number. A loop inside a function that calls itself can go below zero without that.
    private const int Resting = -8;

    private const ulong Places = 0x1111111111111111;

    // The iterations left for the version without jumps or, under Resting, the times left for the normal one.
    private int _left;
    private int _rest;

    // What the current windows have seen.
    private int _windows;
    private int _hard;
    private bool _isRepeated;

    // Whether this window started with the loop, and the stretches that have ended inside the loop since the last one that did.
    private bool _isFirst;
    private int _stretches;
    private bool _wasLong;

    // How the tests of two places of the loop ended, in four bits each time, now and in the last window that started with the loop.
    private ulong _first;
    private ulong _second;
    private ulong _firstBefore;
    private ulong _secondBefore;

    /// <summary>Gets a value indicating whether the loop does not have to remember how its tests end.</summary>
    public bool IsSettled { get; private set; }

    /// <summary>Returns whether a loop that starts uses the version without jumps, which has to call <see cref="Begin"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Starts() => _left >= Resting || ++_left >= Resting;

    /// <summary>Starts the version without jumps.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Begin()
    {
        if (_left > (IsSettled ? Stretch / 2 : 0))
        {
            _left -= StartCost;
        }
        else
        {
            BeginWindow();
        }
    }

    /// <summary>Returns whether the version without jumps has another iteration, if the loop does.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool GoesOn() => --_left >= 0;

    /// <summary>Returns whether the version without jumps has to go on, after it has stopped.</summary>
    /// <param name="enough">How many tests that are hard to guess, in 128 iterations, pay for the work of that version.</param>
    /// <remarks>If it stopped with iterations left, the loop has ended. If it rests, the same loop did that in another call.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Stays(int enough) => _left is < 0 and >= Resting && EndsWindow(enough);

    /// <summary>
    /// Remembers how a test ended: a number under 16, whose last two bits tell the ends that the version without jumps does not
    /// have to guess.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Remember(int place, int end)
    {
        if (place == 0)
        {
            _first = (_first << 4) | (uint)end;
        }
        else
        {
            _second = (_second << 4) | (uint)end;
        }
    }

    /// <summary>
    /// Remembers which operand ends a condition, or that none does. Returns true, so that it can be part of the condition.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Ends(int place, bool first, bool second = false, bool third = false, bool fourth = false)
    {
        var ends = Bit(first) | (Bit(second) << 1) | (Bit(third) << 2) | (Bit(fourth) << 3);
        Remember(place, BitOperations.TrailingZeroCount(ends | 16));
        return true;

        static uint Bit(bool value) => Unsafe.BitCast<bool, byte>(value);
    }

    /// <summary>Starts to look at how the tests end, in a loop that starts too.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeginWindow()
    {
        IsSettled = false;
        _left = Window;
        _isFirst = _windows == 0;
        _wasLong = _stretches > LearnedStretches;
        _stretches = 0;
    }

    /// <summary>Ends a window or a stretch inside a loop. Returns whether the version without jumps goes on.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool EndsWindow(int enough)
    {
        _left = Window;
        if (IsSettled)
        {
            IsSettled = false;
            _stretches++;
            return true;
        }

        var hard = HardOf(_first) + HardOf(_second);
        if (_isFirst)
        {
            _isFirst = false;
            _isRepeated = hard > 0 && !_wasLong && 2 * (Guesses(_first ^ _firstBefore) + Guesses(_second ^ _secondBefore)) <= hard;
            (_firstBefore, _secondBefore) = (_first, _second);
        }

        _hard += hard;
        (_first, _second) = (0, 0);
        if (++_windows < Windows)
        {
            return true;
        }

        var isHard = _hard >= enough && !_isRepeated;
        (_windows, _hard, _isRepeated) = (0, 0, false);
        if (isHard)
        {
            IsSettled = true;
            _left = Stretch;
            _rest = 0;
            return true;
        }

        _rest = Math.Min((_rest * 2) + 1, LongestRest);
        _left = Resting - 1 - _rest;
        return false;
    }

    /// <summary>
    /// Returns how many tests are hard to guess, when each one is compared with the one 1, 2, 3 or 4 times before. Of these four
    /// numbers, it is the least.
    /// </summary>
    private static int HardOf(ulong ends)
    {
        var least = Window;
        for (var distance = 4; distance <= 16; distance += 4)
        {
            least = Math.Min(least, Guesses((ends ^ (ends >> distance)) & (ulong.MaxValue >> distance)));
        }

        return least;
    }

    /// <summary>Returns how many ends are different in a way that the normal version has to guess and the other one does not.</summary>
    /// <param name="changes">The bits that are different.</param>
    private static int Guesses(ulong changes) =>
        BitOperations.PopCount((changes | (changes >> 1)) & ~((changes >> 2) | (changes >> 3)) & Places);
}
