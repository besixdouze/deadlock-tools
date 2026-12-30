using System.Globalization;
using DeadlockTools.Core.Props;
using Microsoft.Data.Sqlite;

namespace DeadlockTools.Core.Index;

/// <summary>
/// The SQLite asset database in the app's data folder. Holds the VPK directory (path, type, CRC32, size), the
/// archives on disk, the heroes with their dependency paths, and the changes of the last refreshes. Names, counts,
/// paths and checksums only; no game content is ever stored.
/// </summary>
public sealed class IndexStore : IDisposable
{
    public const int SchemaVersion = 1;
    public const int KeptRefreshes = 10;

    private readonly SqliteConnection connection;

    private IndexStore(SqliteConnection connection) => this.connection = connection;

    public string Path => connection.DataSource;

    public static string DefaultPath => System.IO.Path.Combine(Branding.DataFolder, "index.db");

    public static IndexStore Open(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        var store = new IndexStore(connection);
        store.CreateSchema();
        return store;
    }

    private void CreateSchema()
    {
        Execute("""
            pragma journal_mode = wal;
            pragma synchronous = normal;
            create table if not exists meta (key text primary key, value text);
            create table if not exists entries (path text primary key collate nocase, type text not null, crc integer not null, size integer not null, archive integer not null);
            create table if not exists archives (name text primary key collate nocase, size integer not null, mtime text not null);
            create table if not exists refreshes (id integer primary key autoincrement, scanned_utc text not null, from_build integer, to_build integer not null,
                first_scan integer not null, entry_count integer not null, changed_archives text not null, heroes_reindexed integer not null default 0, elapsed_ms integer not null default 0);
            create table if not exists changes (refresh_id integer not null, path text not null, kind text not null, change text not null, old_crc integer, new_crc integer);
            create index if not exists changes_by_refresh on changes (refresh_id);
            create table if not exists heroes (id text primary key, name text not null, model text, released integer not null, bones integer not null, clips integer not null,
                weapon text not null, confidence text not null, warnings integer not null, error text, indexed_utc text not null);
            create table if not exists hero_deps (hero_id text not null, path text not null collate nocase, primary key (hero_id, path));
            create index if not exists deps_by_path on hero_deps (path);
            create table if not exists hero_changes (refresh_id integer not null, hero_id text not null, name text not null, what text not null);
            """);

        // Added after 0.1.1. A new column instead of a new schema version, which would forget what the last patch changed;
        // heroes without it are read again at the next refresh.
        using (var column = Command("select count(*) from pragma_table_info('heroes') where name = 'things'"))
        {
            if (Convert.ToInt32(column.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                Execute("alter table heroes add column things text");
            }
        }

        var version = Get("schema");
        if (version is null)
        {
            Set("schema", SchemaVersion.ToString(CultureInfo.InvariantCulture));
        }
        else if (version != SchemaVersion.ToString(CultureInfo.InvariantCulture))
        {
            // The index is a cache: rebuild it rather than migrate.
            Execute("delete from entries; delete from archives; delete from refreshes; delete from changes; delete from heroes; delete from hero_deps; delete from hero_changes; delete from meta;");
            Set("schema", SchemaVersion.ToString(CultureInfo.InvariantCulture));
        }
    }

    public string? Get(string key)
    {
        using var command = Command("select value from meta where key = $key", ("$key", key));
        return command.ExecuteScalar() as string;
    }

    public void Set(string key, string? value)
    {
        using var command = Command("insert into meta (key, value) values ($key, $value) on conflict(key) do update set value = excluded.value",
            ("$key", key), ("$value", value));
        command.ExecuteNonQuery();
    }

    public int? Build => int.TryParse(Get("build"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var build) ? build : null;

    public Dictionary<string, IndexEntry> LoadEntries()
    {
        var result = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
        using var command = Command("select path, type, crc, size, archive from entries");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var entry = new IndexEntry(reader.GetString(0), reader.GetString(1), (uint)reader.GetInt64(2), (uint)reader.GetInt64(3), (ushort)reader.GetInt32(4));
            result[entry.Path] = entry;
        }

        return result;
    }

    public int EntryCount()
    {
        using var command = Command("select count(*) from entries");
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public List<ArchiveFile> LoadArchives()
    {
        var result = new List<ArchiveFile>();
        using var command = Command("select name, size, mtime from archives");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ArchiveFile(reader.GetString(0), reader.GetInt64(1), DateTime.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return result;
    }

    /// <summary>Applies entry changes, records them and the archives, and returns the refresh id.</summary>
    public long SaveRefresh(int? fromBuild, int toBuild, bool firstScan, IReadOnlyDictionary<string, IndexEntry> current,
        IReadOnlyList<EntryChange> changes, IReadOnlyList<ArchiveFile> archives, IReadOnlyList<string> changedArchives, DateTime scannedUtc)
    {
        using var transaction = connection.BeginTransaction();

        using (var upsert = Command("insert into entries (path, type, crc, size, archive) values ($p, $t, $c, $s, $a) on conflict(path) do update set type = excluded.type, crc = excluded.crc, size = excluded.size, archive = excluded.archive"))
        using (var delete = Command("delete from entries where path = $p"))
        {
            var p = upsert.Parameters.Add("$p", SqliteType.Text);
            var t = upsert.Parameters.Add("$t", SqliteType.Text);
            var c = upsert.Parameters.Add("$c", SqliteType.Integer);
            var s = upsert.Parameters.Add("$s", SqliteType.Integer);
            var a = upsert.Parameters.Add("$a", SqliteType.Integer);
            var dp = delete.Parameters.Add("$p", SqliteType.Text);

            foreach (var change in changes)
            {
                if (change.Change == ChangeKind.Removed)
                {
                    dp.Value = change.Path;
                    delete.ExecuteNonQuery();
                    continue;
                }

                var entry = current[change.Path];
                p.Value = entry.Path;
                t.Value = entry.Type;
                c.Value = (long)entry.Crc32;
                s.Value = (long)entry.Size;
                a.Value = (int)entry.Archive;
                upsert.ExecuteNonQuery();
            }
        }

        Execute("delete from archives");
        using (var insert = Command("insert into archives (name, size, mtime) values ($n, $s, $m)"))
        {
            var n = insert.Parameters.Add("$n", SqliteType.Text);
            var s = insert.Parameters.Add("$s", SqliteType.Integer);
            var m = insert.Parameters.Add("$m", SqliteType.Text);
            foreach (var archive in archives)
            {
                n.Value = archive.Name;
                s.Value = archive.Size;
                m.Value = archive.LastWriteUtc.ToString("O", CultureInfo.InvariantCulture);
                insert.ExecuteNonQuery();
            }
        }

        long refreshId;
        using (var insert = Command("insert into refreshes (scanned_utc, from_build, to_build, first_scan, entry_count, changed_archives) values ($t, $f, $b, $first, $n, $a) returning id",
            ("$t", scannedUtc.ToString("O", CultureInfo.InvariantCulture)), ("$f", fromBuild), ("$b", toBuild), ("$first", firstScan ? 1 : 0), ("$n", current.Count),
            ("$a", string.Join('\n', changedArchives))))
        {
            refreshId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        // A first scan lists everything as added; that is not a change worth keeping row by row.
        if (!firstScan)
        {
            using var insert = Command("insert into changes (refresh_id, path, kind, change, old_crc, new_crc) values ($r, $p, $k, $c, $o, $n)");
            insert.Parameters.AddWithValue("$r", refreshId);
            var p = insert.Parameters.Add("$p", SqliteType.Text);
            var k = insert.Parameters.Add("$k", SqliteType.Text);
            var c = insert.Parameters.Add("$c", SqliteType.Text);
            var o = insert.Parameters.Add("$o", SqliteType.Integer);
            var nw = insert.Parameters.Add("$n", SqliteType.Integer);
            foreach (var change in changes)
            {
                p.Value = change.Path;
                k.Value = change.Kind.ToString();
                c.Value = change.Change.ToString();
                o.Value = change.OldCrc is { } old ? (long)old : DBNull.Value;
                nw.Value = change.NewCrc is { } crc ? (long)crc : DBNull.Value;
                insert.ExecuteNonQuery();
            }
        }

        // Keep the last refresh that found changes past the window: Home shows what the last patch changed.
        var cut = refreshId - KeptRefreshes;
        var keep = LastChangedRefreshId() ?? 0;
        Execute($"delete from changes where refresh_id <= {cut} and refresh_id <> {keep}; delete from hero_changes where refresh_id <= {cut} and refresh_id <> {keep}; delete from refreshes where id <= {cut} and id <> {keep};");
        Set("build", toBuild.ToString(CultureInfo.InvariantCulture));
        Set("last_scan_utc", scannedUtc.ToString("O", CultureInfo.InvariantCulture));
        transaction.Commit();
        return refreshId;
    }

    public void FinishRefresh(long refreshId, int heroesReindexed, TimeSpan elapsed, IReadOnlyList<HeroChange> heroChanges)
    {
        using var transaction = connection.BeginTransaction();
        using (var update = Command("update refreshes set heroes_reindexed = $h, elapsed_ms = $e where id = $id",
            ("$h", heroesReindexed), ("$e", (long)elapsed.TotalMilliseconds), ("$id", refreshId)))
        {
            update.ExecuteNonQuery();
        }

        using (var insert = Command("insert into hero_changes (refresh_id, hero_id, name, what) values ($r, $id, $n, $w)"))
        {
            insert.Parameters.AddWithValue("$r", refreshId);
            var id = insert.Parameters.Add("$id", SqliteType.Text);
            var n = insert.Parameters.Add("$n", SqliteType.Text);
            var w = insert.Parameters.Add("$w", SqliteType.Text);
            foreach (var change in heroChanges)
            {
                id.Value = change.HeroId;
                n.Value = change.Name;
                w.Value = change.What;
                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public Dictionary<string, IndexedHero> LoadHeroes()
    {
        var deps = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using (var command = Command("select hero_id, path from hero_deps"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (!deps.TryGetValue(id, out var list))
                {
                    deps[id] = list = [];
                }

                list.Add(reader.GetString(1));
            }
        }

        var result = new Dictionary<string, IndexedHero>(StringComparer.Ordinal);
        using (var command = Command("select id, name, model, released, bones, clips, weapon, confidence, warnings, error, indexed_utc, things from heroes"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetString(0);
                result[id] = new IndexedHero(id, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt32(3) != 0,
                    reader.GetInt32(4), reader.GetInt32(5), reader.GetString(6), reader.GetString(7), reader.GetInt32(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    DateTime.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    deps.GetValueOrDefault(id) ?? [],
                    HeroThings.Restore(reader.IsDBNull(11) ? null : reader.GetString(11)));
            }
        }

        return result;
    }

    public void SaveHero(IndexedHero hero)
    {
        using var transaction = connection.BeginTransaction();
        using (var upsert = Command("""
            insert into heroes (id, name, model, released, bones, clips, weapon, confidence, warnings, error, indexed_utc, things)
            values ($id, $n, $m, $r, $b, $c, $w, $conf, $warn, $e, $t, $things)
            on conflict(id) do update set name = excluded.name, model = excluded.model, released = excluded.released, bones = excluded.bones,
                clips = excluded.clips, weapon = excluded.weapon, confidence = excluded.confidence, warnings = excluded.warnings,
                error = excluded.error, indexed_utc = excluded.indexed_utc, things = excluded.things
            """,
            ("$id", hero.Id), ("$n", hero.Name), ("$m", hero.Model), ("$r", hero.Released ? 1 : 0), ("$b", hero.Bones), ("$c", hero.Clips),
            ("$w", hero.Weapon), ("$conf", hero.WeaponConfidence), ("$warn", hero.Warnings), ("$e", hero.Error),
            ("$t", hero.IndexedUtc.ToString("O", CultureInfo.InvariantCulture)), ("$things", hero.Things is null ? null : HeroThings.Store(hero.Things))))
        {
            upsert.ExecuteNonQuery();
        }

        using (var delete = Command("delete from hero_deps where hero_id = $id", ("$id", hero.Id)))
        {
            delete.ExecuteNonQuery();
        }

        using (var insert = Command("insert or ignore into hero_deps (hero_id, path) values ($id, $p)"))
        {
            insert.Parameters.AddWithValue("$id", hero.Id);
            var p = insert.Parameters.Add("$p", SqliteType.Text);
            foreach (var path in hero.Dependencies)
            {
                p.Value = path;
                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public void RemoveHero(string heroId)
    {
        using var command = Command("delete from heroes where id = $id; delete from hero_deps where hero_id = $id;", ("$id", heroId));
        command.ExecuteNonQuery();
    }

    private const string RefreshColumns = "id, scanned_utc, from_build, to_build, first_scan, entry_count, changed_archives, heroes_reindexed, elapsed_ms";

    /// <summary>The last refresh, rebuilt from the database, or null before the first scan.</summary>
    public IndexDiff? LastDiff() => ReadDiff($"select {RefreshColumns} from refreshes order by id desc limit 1");

    /// <summary>
    /// The last refresh that found a change after the first scan: what the last patch changed, even when later scans
    /// found nothing. Null when none of the kept refreshes did.
    /// </summary>
    public IndexDiff? LastChangedDiff() => ReadDiff($"select {RefreshColumns} from refreshes r where {ChangedRefresh} order by id desc limit 1");

    private const string ChangedRefresh = """
        first_scan = 0 and (changed_archives <> ''
            or exists (select 1 from changes c where c.refresh_id = r.id) or exists (select 1 from hero_changes h where h.refresh_id = r.id))
        """;

    private long? LastChangedRefreshId()
    {
        using var command = Command($"select id from refreshes r where {ChangedRefresh} order by id desc limit 1");
        return command.ExecuteScalar() is long id ? id : null;
    }

    private IndexDiff? ReadDiff(string sql)
    {
        using var command = Command(sql);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var id = reader.GetInt64(0);
        var scanned = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        int? from = reader.IsDBNull(2) ? null : reader.GetInt32(2);
        var to = reader.GetInt32(3);
        var first = reader.GetInt32(4) != 0;
        var count = reader.GetInt32(5);
        var archives = reader.GetString(6).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var reindexed = reader.GetInt32(7);
        var elapsed = TimeSpan.FromMilliseconds(reader.GetInt64(8));

        var changes = new List<EntryChange>();
        using (var c = Command("select path, kind, change, old_crc, new_crc from changes where refresh_id = $id", ("$id", id)))
        using (var r = c.ExecuteReader())
        {
            while (r.Read())
            {
                changes.Add(new EntryChange(r.GetString(0), Enum.Parse<ResourceKind>(r.GetString(1)), Enum.Parse<ChangeKind>(r.GetString(2)),
                    r.IsDBNull(3) ? null : (uint)r.GetInt64(3), r.IsDBNull(4) ? null : (uint)r.GetInt64(4)));
            }
        }

        var heroes = new List<HeroChange>();
        using (var c = Command("select hero_id, name, what from hero_changes where refresh_id = $id", ("$id", id)))
        using (var r = c.ExecuteReader())
        {
            while (r.Read())
            {
                heroes.Add(new HeroChange(r.GetString(0), r.GetString(1), r.GetString(2)));
            }
        }

        return new IndexDiff(id, from, to, scanned, first, count, changes, archives, heroes, reindexed, elapsed);
    }

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    public void Dispose()
    {
        connection.Dispose();
        SqliteConnection.ClearAllPools();
    }
}
