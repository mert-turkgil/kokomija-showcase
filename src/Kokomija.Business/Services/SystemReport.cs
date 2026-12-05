using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>What the cleanup did since the last report: added up run after run, cleared when a report goes out.</summary>
    public record CleanupTally(int Moved, int Deleted, int Temp, int Runs, IReadOnlyList<string> Problems)
    {
        public static readonly CleanupTally None = new(0, 0, 0, 0, Array.Empty<string>());
    }

    /// <summary>Where the system report stands: when one last went out, the last try that failed, and the cleanup since.</summary>
    public record SystemReportState(DateTime? SentAt, DateTime? TriedAt, string? LastError, CleanupTally Cleanup);

    /// <summary>When the developer's system report is due. Kept apart so the rule can be tested without a clock.</summary>
    public static class SystemReportSchedule
    {
        public const int DefaultIntervalDays = 90;

        /// <summary>A failed send is tried again after this long, not on every check.</summary>
        public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(1);

        /// <summary>
        /// Due when none has gone out yet, or the interval has passed since the last one; after a failed try, not again within a day.
        /// </summary>
        public static bool IsDue(SystemReportState state, DateTime now, int intervalDays)
        {
            if (state.TriedAt.HasValue && (state.SentAt == null || state.TriedAt > state.SentAt) && now - state.TriedAt.Value < RetryAfter)
                return false;
            return state.SentAt == null || now - state.SentAt.Value >= TimeSpan.FromDays(Math.Max(1, intervalDays));
        }
    }

    /// <summary>
    /// The system report's memory, in SiteSettings (category <c>SystemReport</c>), so a restart or a deploy neither sends the report
    /// again nor loses what the cleanup did. Before this lived only in the workers' timers, every deploy sent three e-mails.
    /// </summary>
    public interface ISystemReportLedger
    {
        Task<SystemReportState> ReadAsync();
        Task AddCleanupAsync(int moved, int deleted, int temp, IEnumerable<string> problems);
        /// <summary>The report went out: remember when, and start the cleanup tally again.</summary>
        Task MarkSentAsync(DateTime at);
        /// <summary>The report couldn't be sent: remember when and why; the tally is kept for the next try.</summary>
        Task MarkFailedAsync(DateTime at, string error);
    }

    public class SystemReportLedger : ISystemReportLedger
    {
        public const string Category = "SystemReport";
        private const string SentKey = "SystemReport.SentAt";
        private const string TriedKey = "SystemReport.TriedAt";
        private const string ErrorKey = "SystemReport.LastError";
        private const string MovedKey = "SystemReport.Cleanup.Moved";
        private const string DeletedKey = "SystemReport.Cleanup.Deleted";
        private const string TempKey = "SystemReport.Cleanup.Temp";
        private const string RunsKey = "SystemReport.Cleanup.Runs";
        private const string ProblemsKey = "SystemReport.Cleanup.Problems";
        private const int MaxValue = 2000;      // SiteSettings.Value
        private const int MaxProblems = 10;

        private readonly IUnitOfWork _unitOfWork;

        public SystemReportLedger(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<SystemReportState> ReadAsync()
        {
            var rows = await RowsAsync();
            string? Text(string key) => rows.TryGetValue(key, out var row) && !string.IsNullOrEmpty(row.Value) ? row.Value : null;
            int Number(string key) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            DateTime? Date(string key) => DateTime.TryParse(Text(key), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

            var problems = Text(ProblemsKey)?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            return new SystemReportState(Date(SentKey), Date(TriedKey), Text(ErrorKey),
                new CleanupTally(Number(MovedKey), Number(DeletedKey), Number(TempKey), Number(RunsKey), problems));
        }

        public async Task AddCleanupAsync(int moved, int deleted, int temp, IEnumerable<string> problems)
        {
            var state = await ReadAsync();
            var rows = await RowsAsync();
            var all = state.Cleanup.Problems
                .Concat(problems.Select(p => p.Replace('\n', ' ').Replace('\r', ' ').Trim()).Where(p => p.Length > 0))
                .TakeLast(MaxProblems);
            await SetAsync(rows, MovedKey, Invariant(state.Cleanup.Moved + moved));
            await SetAsync(rows, DeletedKey, Invariant(state.Cleanup.Deleted + deleted));
            await SetAsync(rows, TempKey, Invariant(state.Cleanup.Temp + temp));
            await SetAsync(rows, RunsKey, Invariant(state.Cleanup.Runs + 1));
            await SetAsync(rows, ProblemsKey, string.Join('\n', all));
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task MarkSentAsync(DateTime at)
        {
            var rows = await RowsAsync();
            await SetAsync(rows, SentKey, Stamp(at));
            await SetAsync(rows, TriedKey, Stamp(at));
            await SetAsync(rows, ErrorKey, string.Empty);
            foreach (var key in new[] { MovedKey, DeletedKey, TempKey, RunsKey })
                await SetAsync(rows, key, "0");
            await SetAsync(rows, ProblemsKey, string.Empty);
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task MarkFailedAsync(DateTime at, string error)
        {
            var rows = await RowsAsync();
            await SetAsync(rows, TriedKey, Stamp(at));
            await SetAsync(rows, ErrorKey, error);
            await _unitOfWork.SaveChangesAsync();
        }

        private async Task<Dictionary<string, SiteSetting>> RowsAsync() =>
            (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category)).ToDictionary(s => s.Key);

        private async Task SetAsync(Dictionary<string, SiteSetting> rows, string key, string value)
        {
            if (value.Length > MaxValue) value = value[..MaxValue];
            if (rows.TryGetValue(key, out var row))
            {
                row.Value = value;
                return;
            }
            row = new SiteSetting { Key = key, Value = value, Category = Category };
            rows[key] = row;
            await _unitOfWork.SiteSettings.AddAsync(row);
        }

        private static string Invariant(int n) => n.ToString(CultureInfo.InvariantCulture);
        private static string Stamp(DateTime at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }
}
