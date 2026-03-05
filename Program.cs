using System.Buffers;
using System.Text;

const int  SentencesToGenerate = 1;
const int  PrefixLength = 2; // N >= 1
const int  MaxTokens = 10_000; // safety limit, infinite loop protection
const bool Enable_PrintStatistics = true;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

var _rnd = new Random( Environment.TickCount );

// ngrams[prefix] -> (nextWord -> count)
var ngrams = new Dictionary<PrefixKey, Dictionary<string, int>>( PrefixKeyComparer.Instance );

// Sliding prefix window (ring buffer)
var window = new SlidingWindow( PrefixLength, fill: string.Empty );

// Building model
foreach (var line in Stdin_ReadLines()) {
    foreach (var word in SplitWords( line )) {
        AddTransition( ngrams, window, word );
        window.Push( word );
    }
}

// add terminators to avoid leaving hanging states at the end
for (int i = 0; i < PrefixLength; i++) {
    AddTransition( ngrams, window, string.Empty );
    window.Push( string.Empty );
}

// Cache possible starts (words with a capital letter)
var starters = ngrams.Keys
    .Where( k =>
        k.Words.Length > 0
        && k.Words[0].Length > 0
        && char.IsUpper( k.Words[0][0] ) )
    .ToArray();

PrefixKey state = starters.Length > 0
    ? starters[_rnd.Next( starters.Length )]
    : window.ToKey(); // fallback

var output = new List<string>( capacity: 256 );
output.AddRange(
    state.Words.Where( w => w.Length > 0 ) );

int sentences = 0;

for (
    int step = 0;
    step < MaxTokens
        && sentences < SentencesToGenerate; 
    step++) 
{
    if (!ngrams.TryGetValue( state, out var nextCounts ) 
        || nextCounts.Count == 0)
    {
        // if we suddenly hit a dead end, restart from the starting prefix
        if (starters.Length == 0) break;

        state = starters[_rnd.Next( starters.Length )];
        output.AddRange(
            state.Words.Where( w => w.Length > 0 ) );

        continue;
    }

    var nextWord = WeightedPick( nextCounts );
    if (nextWord.Length == 0) break; // terminator

    output.Add( nextWord );

    if (EndsOfSentence( nextWord )) sentences++;

    // next state = shifted prefix + nextWord
    state = state.ShiftAdd( nextWord );
}

#pragma warning disable CS0162 // It depends on const value Enable_PrintStatistics
if (Enable_PrintStatistics) {
    Print_TopBranchingNgrams( ngrams );
    Console.WriteLine();

    Print_ModelStats( ngrams );
    Console.WriteLine();
}
#pragma warning restore CS0162

Console.WriteLine( string.Join( ' ', output ) );

static void Print_ModelStats(
    Dictionary<PrefixKey, Dictionary<string, int>> ngrams )
{
    int prefixCount = ngrams.Count;
    int transitionCount = 0;
    int totalObservations = 0;

    var uniqueWords = new HashSet<string>( StringComparer.Ordinal );

    foreach (var (prefix, nextCounts) in ngrams) {
        transitionCount += nextCounts.Count;

        foreach (var (word, count) in nextCounts) {
            uniqueWords.Add( word );
            totalObservations += count;
        }

        foreach (var w in prefix.Words)
            uniqueWords.Add( w );
    }

    Console.WriteLine( "## Model statistics:" + Environment.NewLine );
    Console.WriteLine( $"Prefixes (states):        {prefixCount}" );
    Console.WriteLine( $"Unique transitions:       {transitionCount}" );
    Console.WriteLine( $"Total observations:       {totalObservations}" );
    Console.WriteLine( $"Unique words:             {uniqueWords.Count}" );

    if (prefixCount > 0) {
        Console.WriteLine(
            $"Avg transitions / state:  {(double)transitionCount / prefixCount:F2}" );
        Console.WriteLine( 
            $"Avg observations / state: {(double)totalObservations / prefixCount:F2}" );
    }
}

static void Print_TopBranchingNgrams(
    Dictionary<PrefixKey, Dictionary<string, int>> ngrams,
    int top = 15,
    int minObservations = 1,
    int nextWordsToShow = 5)
{
    var items = ngrams
        .Select( kvp => {
            var prefix = kvp.Key;
            var nextCounts = kvp.Value;

            int uniqueNext = nextCounts.Count;
            int observations = 0;
            foreach (var c in nextCounts.Values)
                observations += c;

            return new {
                Prefix = prefix,
                UniqueNext = uniqueNext,
                Observations = observations,
                NextCounts = nextCounts
            };
        } )
        .Where( x => x.Observations >= minObservations )
        .OrderByDescending( x => x.UniqueNext )
        .ThenByDescending( x => x.Observations )
        .Take( top )
        .ToList();

    Console.WriteLine(
        $"## Top {items.Count} most-branching n-grams:"
        + Environment.NewLine );

    foreach (var x in items) {
        var preview = x.NextCounts
            .OrderByDescending( p => p.Value )
            .Take( nextWordsToShow )
            .Select( p => $"{p.Key}({p.Value})" );

        Console.WriteLine(
            $"{string.Join( " ", x.Prefix.Words )}"
            + $" → {string.Join( " | ", preview )} ..." );
    }
    Console.WriteLine();

    foreach (var x in items) {
        var preview = x.NextCounts
            .OrderByDescending( p => p.Value )
            .Take( nextWordsToShow )
            .Select( p => $"{p.Key} ({p.Value})" );

        Console.WriteLine(
            $"{string.Join( " ", x.Prefix.Words )}"
            + $" → {x.UniqueNext} unique next, {x.Observations} observations" );
    }
}

static bool EndsOfSentence( string token )
{
    var last = token[^1];

    return
        last == '.'
        || last == '!'
        || last == '?';
}

string WeightedPick( Dictionary<string, int> counts )
{
    // sum may be > int.MaxValue on very large cases
    int total = 0;
    foreach (var c in counts.Values)
        total += c;

    int r = _rnd.Next( total );
    foreach (var (word, c) in counts) {
        r -= c;
        if (r < 0) return word;
    }

    // shouldn't happen
    return counts.Keys.First();
}

static void AddTransition(
    Dictionary<PrefixKey, Dictionary<string, int>> ngrams,
    SlidingWindow window,
    string nextWord )
{
    var key = window.ToKey();

    if (!ngrams.TryGetValue( key, out var nextCounts )) {
        nextCounts = new Dictionary<string, int>( StringComparer.Ordinal );
        ngrams[key] = nextCounts;
    }

    nextCounts.TryGetValue( nextWord, out int cur );
    nextCounts[nextWord] = cur + 1;
}

static string[] SplitWords( string line ) =>
    line.Split(
        (char[]?)null, // null separator --> split by all whitespace, not only ' '
        StringSplitOptions.RemoveEmptyEntries
        | StringSplitOptions.TrimEntries );

static IEnumerable<string> Stdin_ReadLines()
{
    string? line;
    while ((line = Console.ReadLine()) is not null)
        yield return line;
}

/// <summary>
/// Fixed-length ring buffer for the prefix window.
/// </summary>
sealed class SlidingWindow
{
    public int Size => _buf.Length;

    public SlidingWindow( int size, string fill )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan( size, 1 );

        _buf = [.. Enumerable.Repeat( fill, size )];
        _pos = 0;
    }

    public void Push( string word )
    {
        _buf[_pos] = word;
        _pos = (_pos + 1) % _buf.Length;
    }

    public PrefixKey ToKey()
    {
        // take an immutable snapshot of a window in a logical order:
        // (_pos .. end) + (0 .. _pos-1)
        var arr = new string[_buf.Length];
        int j = 0;
        for (int i = _pos; i < _buf.Length; i++)
            arr[j++] = _buf[i];

        for (int i = 0; i < _pos; i++)
            arr[j++] = _buf[i];

        return new PrefixKey( arr );
    }

    private readonly string[] _buf;
    private int _pos; // position of the next record
}

/// <summary>
/// Immutable N-gram key.
/// </summary>
readonly struct PrefixKey
{
    public readonly string[] Words;

    public PrefixKey( string[] words )
    {
        ArgumentNullException.ThrowIfNull( words );

        Words = words;
        _hash = ComputeHash( words );
    }

    public PrefixKey ShiftAdd( string nextWord )
    {
        // The new array (N) is the primary allocation location during generation.
        // Can be optimized for maximum performance (see below).
        var n = Words.Length;
        var arr = new string[n];
        for (int i = 1; i < n; i++)
            arr[i - 1] = Words[i];

        arr[n - 1] = nextWord;
        
        return new PrefixKey( arr );
    }

    public override int GetHashCode() => _hash;

    private static int ComputeHash( string[] a )
    {
        // fast combined hash (ordinal)
        var hc = new HashCode();
        for (int i = 0; i < a.Length; i++)
            hc.Add( a[i], StringComparer.Ordinal );

        return hc.ToHashCode();
    }

    private readonly int _hash;
}

sealed class PrefixKeyComparer : IEqualityComparer<PrefixKey>
{
    public static readonly PrefixKeyComparer Instance = new();

    public bool Equals( PrefixKey x, PrefixKey y )
    {
        if (x.Words.Length != y.Words.Length)
            return false;

        for (int i = 0; i < x.Words.Length; i++) {
            if (!string.Equals(
                    x.Words[i], y.Words[i],
                    StringComparison.Ordinal ))
                return false;
        }

        return true;
    }

    public int GetHashCode( PrefixKey obj ) => obj.GetHashCode();
}