using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Chooses between the two versions of a loop. The normal one has a jump for each test. The other one has fewer jumps and more
/// work, so it is faster only when the processor cannot guess how the tests end.
/// </summary>
/// <remarks>
/// <para>
/// The version without jumps remembers how its tests end in windows of 16 iterations. A test that ends like one of the last four
/// times is easy to guess. When few of the tests of eight windows are hard to guess, the loop goes back to the normal version, and
/// looks at them again after 1, 3, 7 and finally 1023 times. If not, it looks again after 8192 iterations.
/// </para>
/// <para>
/// A processor also learns data that comes again after thousands of iterations, such as a small board, so tests without an order
/// can be easy. There are two answers. When the length of the loop is known, its versions race: each one does a few thousand
/// iterations with a clock, and the faster one goes on. The normal version runs for a while first, to learn what it can. The next
/// races are further and further apart, so they take a small part of the time. When the length is not known, the tests are easy
/// if they end like the first ones of the previous time that a window started with the loop.
/// </para>
/// <para>The choice never changes what a program does, so it does not matter when two loops share a forecast.</para>
/// </remarks>
public struct VelaForecast
{
    private const int Window = 16;
    private const int Windows = 8;
    private const int Stretch = 8192;
    private const int LongestRest = 1023;

    // A loop that runs a few iterations each time gains little, and starting it has a cost too.
    private const int StartCost = 3;

    // A processor does not learn a loop with more iterations than these stretches have.
    private const int LearnedStretches = 1;

    // The normal version is in use below this number, which is far from zero because a loop can add its length to it.
    private const long Resting = -(1L << 62);

    // In a race, the versions take turns of at least this many iterations. It ends after some turns, or before if it is long or
    // the version without jumps is much slower.
    private const int Turn = 4096;
    private const int Turns = 8;
    private const int LongestRace = 1 << 15;
    private const double Hopeless = 1.5;

    // The iterations that the normal version has to learn before a race, and the least and most between two races.
    private const int Learning = 1 << 17;
    private const int ShortestPeace = 1 << 20;
    private const int LongestPeace = 1 << 22;
    private const int ShortestNormalPeace = 1 << 22;
    private const int LongestNormalPeace = 1 << 26;

    // A loop this long gains more if it does not race, and loses more if the wrong version does.
    private const int LongLoop = 1 << 16;

    private const ulong Places = 0x1111111111111111;

    // The iterations left for the version without jumps or, under Resting, what is left for the normal one.
    private long _left;
    private int _rest;

    // What the current windows have seen: how the tests of two places of the loop ended, in four bits each time.
    private int _windows;
    private int _hard;
    private ulong _first;
    private ulong _second;

    // The stretches that have ended inside the loop. Then, for loops that do not race: whether this window started with the loop,
    // how the tests of the last one that did ended, and whether they have ended in the same way again.
    private int _stretches;
    private bool _isFirst;
    private ulong _firstBefore;
    private ulong _secondBefore;
    private bool _isRepeated;
    private bool _wasLong;

    // The turn of a race, from 1, or zero outside one. The odd ones are of the normal version. Then when it started, its iterations,
    // the ones of all the turns, and the least time that each version has taken for an iteration.
    private int _turn;
    private bool _isNewTurn;
    private long _clock;
    private long _length;
    private long _raced;
    private double _normalTime;
    private double _otherTime;

    // The iterations until the next race, how many there were after the last one, and who won it.
    private long _untilRace;
    private long _peace;
    private bool _wonWithoutJumps;

    /// <summary>Gets a value indicating whether the loop does not have to remember how its tests end.</summary>
    public bool IsSettled { get; private set; }

    /// <summary>Returns whether a loop that starts uses the version without jumps, which has to call <see cref="Begin"/>.</summary>
    /// <param name="length">How many iterations the loop has, or 128 when that is not known and its versions do not race.</param>
    /// <remarks>It calls nothing, because a call takes registers from the normal version.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Starts(long length = Window * Windows)
    {
        if (_left >= Resting)
        {
            return true;
        }

        _left += length;
        return false;
    }

    /// <summary>Starts the version without jumps. It can have no iterations, and then the normal code after it does them all.</summary>
    /// <param name="length">How many iterations the loop has, or 0 when its versions do not race.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Begin(long length = 0)
    {
        if (_left > (IsSettled ? Stretch / 2 : 0))
        {
            _left -= StartCost;
        }
        else
        {
            BeginWindow(length);
        }
    }

    /// <summary>
    /// Ends a loop that has called <see cref="Begin"/>. A turn of the normal version starts here, because the code that has just
    /// run is a copy of it, and the processor has not learned the copy.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void End()
    {
        if (_isNewTurn)
        {
            StartClock(0);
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

    /// <summary>Starts a window, or goes on with a race, in a loop that starts.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void BeginWindow(long length)
    {
        (_wasLong, _stretches) = (_stretches > LearnedStretches, 0);
        if (length is 0 or >= LongLoop || (_turn == 0 && _untilRace > 0))
        {
            LookAtTests();
            _isFirst = length == 0 && _windows == 0;
        }
        else if (_turn == 0)
        {
            StartRace(Learning);
        }
        else if (_turn % 2 == 0 && _length < Turn)
        {
            _length += length;
            _left = Stretch / 2;
        }
        else
        {
            NextTurn(length);
        }
    }

    /// <summary>Ends a window or a stretch inside a loop. Returns whether the version without jumps goes on.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool EndsWindow(int enough)
    {
        if (_turn % 2 != 0)
        {
            // The loop has started again inside itself, and that one is in a turn of the normal version.
            return false;
        }

        if (_turn != 0 && _stretches * (Stretch / 2) < LongLoop)
        {
            _stretches++;
            _left = Stretch / 2;
            return true;
        }

        if (IsSettled)
        {
            _stretches++;
            LookAtTests();
            return true;
        }

        _left = Window;
        var hard = HardOf(_first) + HardOf(_second);
        if (_isFirst)
        {
            _isFirst = false;
            _isRepeated = !_wasLong && 2 * (Guesses(_first ^ _firstBefore) + Guesses(_second ^ _secondBefore)) <= hard;
            (_firstBefore, _secondBefore) = (_first, _second);
        }

        _hard += hard;
        (_first, _second) = (0, 0);
        if (++_windows < Windows)
        {
            return true;
        }

        IsSettled = _hard >= enough && !_isRepeated;
        (_windows, _hard, _isRepeated) = (0, 0, false);
        if (IsSettled)
        {
            _untilRace -= Stretch;
            _left = Stretch;
            _rest = 0;
            return true;
        }

        _rest = Math.Min((_rest * 2) + 1, LongestRest);
        _left = Resting - (_rest * Window * Windows);
        return false;
    }

    /// <summary>Starts the windows that look at how the tests end. If there was a race, it is over.</summary>
    private void LookAtTests()
    {
        IsSettled = false;
        _left = Window;
        _turn = 0;
    }

    /// <summary>Leaves the loop to the normal version for some iterations. Then a race starts.</summary>
    private void StartRace(long after)
    {
        IsSettled = true;
        _left = Resting - after;
        _turn = 1;
        (_clock, _raced) = (0, 0);
        (_normalTime, _otherTime) = (double.MaxValue, double.MaxValue);
    }

    /// <summary>Ends a turn of a race and starts the next one, or the race itself. The turns are the time between two starts.</summary>
    private void NextTurn(long length)
    {
        const long NormalTurn = Resting - Turn;
        if (_clock != 0)
        {
            _length += _turn % 2 != 0 ? _left - NormalTurn : 0;
            var time = (Stopwatch.GetTimestamp() - _clock) / (double)_length;
            if (_turn % 2 != 0)
            {
                _normalTime = Math.Min(_normalTime, time);
            }
            else
            {
                _raced += _length;
                _otherTime = Math.Min(_otherTime, time);
                if (_turn == Turns || _raced >= LongestRace || _otherTime > _normalTime * Hopeless)
                {
                    EndRace();
                    return;
                }
            }

            _turn++;
        }

        StartClock(length);
        _isNewTurn = _turn % 2 != 0;
        _left = _isNewTurn ? NormalTurn : Stretch / 2;
    }

    private void StartClock(long length)
    {
        _isNewTurn = false;
        (_clock, _length) = (Stopwatch.GetTimestamp(), length);
    }

    /// <summary>Goes on with the faster version.</summary>
    private void EndRace()
    {
        var wins = _otherTime < _normalTime;
        _peace = wins
            ? Math.Clamp(_wonWithoutJumps ? _peace * 2 : 0, ShortestPeace, LongestPeace)
            : Math.Clamp(_wonWithoutJumps ? 0 : _peace * 4, ShortestNormalPeace, LongestNormalPeace);
        _wonWithoutJumps = wins;
        if (wins)
        {
            (_turn, _untilRace, _left) = (0, _peace, Stretch);
        }
        else
        {
            StartRace(_peace);
        }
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
