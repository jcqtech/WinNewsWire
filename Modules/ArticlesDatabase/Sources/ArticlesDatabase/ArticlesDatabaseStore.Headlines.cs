using Microsoft.Data.Sqlite;
using WinNewsWire.Articles;
using WinNewsWire.Database;

namespace WinNewsWire.ArticlesDatabase;

public sealed record TodayArticleID(string AccountID, string FeedID, string ArticleID, DateTime Date, bool Unread);

public sealed partial class ArticlesDatabaseStore
{
    public Task<TodayArticleID[]> FetchTodayArticleIDsAsync(IEnumerable<string> feedIDs, DateTime cutoff)
    {
        var ids = feedIDs.Distinct(StringComparer.Ordinal).ToArray();
        return Queue.RunAsync(db => Task.FromResult(ReadTodayArticleIDs(db, AccountID, ids, cutoff)));
    }

    public static TodayArticleID[] ReadTodayArticleIDs(SqliteConnection db, string accountID, string[] feedIDs,
        DateTime cutoff, SqliteTransaction? transaction = null)
    {
        var rows = new List<TodayArticleID>();
        foreach (var batch in feedIDs.Chunk(500))
        {
            using var query = db.CreateCommand();
            query.Transaction = transaction;
            query.CommandText = $"""
                SELECT a.feedID, a.articleID, COALESCE(a.datePublished, s.dateArrived), s.read
                FROM articles a JOIN statuses s USING(articleID)
                WHERE a.feedID IN ({string.Join(",", batch.Select((_, i) => $"@f{i}"))})
                AND COALESCE(a.datePublished, s.dateArrived) > @cutoff;
                """;
            query.Parameters.AddWithValue("@cutoff", cutoff.ToUnixTimestamp());
            for (int i = 0; i < batch.Length; i++) query.Parameters.AddWithValue($"@f{i}", batch[i]);
            using var reader = query.ExecuteReader();
            while (reader.Read())
                rows.Add(new(accountID, reader.GetString(0), reader.GetString(1), reader.GetUnixTime(2), !reader.GetBool(3)));
        }
        return rows.ToArray();
    }

    // A widget can select a subscription while the app is closed. Opening a normal store would
    // create/migrate tables and populate the full article cache, neither of which is needed here.
    public static (int Total, int Unread, Article[] Articles) ReadFeedHeadlines(
        string databasePath, string accountID, string feedID, bool unreadOnly, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
        }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction(deferred: true);
        using var query = db.CreateCommand();
        query.Transaction = transaction;
        query.Parameters.AddWithValue("@feed", feedID);
        query.CommandText = """
            SELECT COUNT(*), COUNT(*) FILTER (WHERE s.read = 0)
            FROM articles a JOIN statuses s USING(articleID) WHERE a.feedID = @feed;
            """;
        int total, unread;
        using (var counts = query.ExecuteReader())
        {
            counts.Read();
            total = counts.GetInt32(0);
            unread = counts.GetInt32(1);
        }
        query.CommandText = """
            SELECT a.articleID, a.title, COALESCE(a.datePublished, s.dateArrived), s.read,
                   CASE WHEN TRIM(COALESCE(a.title, '')) = ''
                        THEN SUBSTR(COALESCE(a.contentHTML, a.contentText, a.summary), 1, 4096) END
            FROM articles a JOIN statuses s USING(articleID)
            WHERE a.feedID = @feed AND (@unread = 0 OR s.read = 0)
            ORDER BY COALESCE(a.datePublished, s.dateArrived) DESC, a.articleID LIMIT @limit;
            """;
        query.Parameters.AddWithValue("@unread", unreadOnly);
        query.Parameters.AddWithValue("@limit", limit);
        var articles = new List<Article>();
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                var id = rows.GetString(0);
                var date = rows.GetUnixTime(2);
                articles.Add(new(accountID, id, feedID, id, rows.GetStringOrNull(1), rows.GetStringOrNull(4),
                    null, null, null, null, null, null, date, null, null, null, new ArticleStatus(id, rows.GetBool(3), date)));
            }
        }
        transaction.Commit();
        return (total, unread, articles.ToArray());
    }
}
