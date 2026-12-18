using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace RelayDesk;

/// <summary>SQLite 数据访问。演示项目直接写 SQL，方便看清并发和事务。</summary>
public sealed class Store
{
    private static readonly HashSet<string> AllowedTeams = new() { "仓储", "财务", "客服" };
    private static readonly HashSet<string> AllowedPriorities = new() { "low", "normal", "high" };

    private readonly string _connectionString;

    public Store(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            ForeignKeys = true,
            DefaultTimeout = 5,
            Pooling = true,
        }.ToString();
    }

    public static string NowIso() =>
        DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static int Exec(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        params (string Name, object? Value)[] args)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        params (string Name, object? Value)[] args)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command.ExecuteScalar();
    }

    public void Initialize()
    {
        using var connection = Open();
        Exec(connection, null, "PRAGMA journal_mode=WAL;");
        Exec(connection, null, "PRAGMA busy_timeout=5000;");

        var schemaPath = Path.Combine(AppContext.BaseDirectory, "schema.sql");
        using (var command = connection.CreateCommand())
        {
            command.CommandText = File.ReadAllText(schemaPath);
            command.ExecuteNonQuery();
        }

        EnsureArticles(connection);
        SeedDemo(connection);
    }

    private static void EnsureArticles(SqliteConnection connection)
    {
        var articles = new (string Code, string Keyword, string Advice)[]
        {
            ("KB-01", "库存", "核对仓库编码、同步时间和差异数量，再确认是否为同一批次。"),
            ("KB-02", "发票", "先确认发票号码和订单是否一致，再检查是否重复提交。"),
            ("KB-03", "打印机", "核对设备编号和打印队列，确认是否卡纸或缺纸。"),
            ("KB-04", "权限", "确认申请人所在部门和角色，再按最小权限原则处理。"),
            ("KB-05", "退货", "确认退货单在仓储和财务两个系统里的状态与时间。"),
        };
        foreach (var (code, keyword, advice) in articles)
        {
            Exec(
                connection,
                null,
                "INSERT OR IGNORE INTO articles (code, keyword, advice) VALUES (@c, @k, @a)",
                ("@c", code),
                ("@k", keyword),
                ("@a", advice));
        }
    }

    private static void SeedDemo(SqliteConnection connection)
    {
        var users = Convert.ToInt64(Scalar(connection, null, "SELECT COUNT(*) FROM users"));
        if (users > 0) return;

        using var transaction = connection.BeginTransaction();
        var now = NowIso();
        var password = PasswordHasher.Hash("demo1234");

        var requester = InsertUser(connection, transaction, "requester", "申请人", "requester", password, now);
        var agent1 = InsertUser(connection, transaction, "agent1", "客服 A", "agent", password, now);
        var agent2 = InsertUser(connection, transaction, "agent2", "客服 B", "agent", password, now);
        var admin = InsertUser(connection, transaction, "admin", "管理员", "admin", password, now);

        var seedTime = DateTime.UtcNow;
        var t1 = InsertTicket(
            connection, transaction,
            "库存同步后少了 8 件",
            "仓储同事反馈：13:20 同步后系统数量比手工台账少 8 件，涉及华东仓。",
            "仓储", "high", 0, 1, requester, null,
            seedTime.AddHours(-3), seedTime.AddHours(-3));
        InsertEvent(connection, transaction, t1, requester, "created", null, 0, null, 1, "创建工单", seedTime.AddHours(-3));

        var t2 = InsertTicket(
            connection, transaction,
            "发票号码和订单对不上",
            "财务发现发票号 INV-2026-0812 和订单号不一致。",
            "财务", "normal", 1, 2, requester, agent1,
            seedTime.AddHours(-6), seedTime.AddHours(-5));
        InsertEvent(connection, transaction, t2, requester, "created", null, 0, null, 1, "创建工单", seedTime.AddHours(-6));
        InsertEvent(connection, transaction, t2, agent1, "claim", 0, 1, 1, 2, "接单", seedTime.AddHours(-5));

        var t3 = InsertTicket(
            connection, transaction,
            "打印机离线",
            "客服工位打印机显示离线，无法打印退货单。",
            "客服", "low", 2, 3, requester, agent2,
            seedTime.AddHours(-26), seedTime.AddHours(-24));
        InsertEvent(connection, transaction, t3, requester, "created", null, 0, null, 1, "创建工单", seedTime.AddHours(-26));
        InsertEvent(connection, transaction, t3, agent2, "claim", 0, 1, 1, 2, "接单", seedTime.AddHours(-25));
        InsertEvent(connection, transaction, t3, agent2, "resolve", 1, 2, 2, 3, "办结", seedTime.AddHours(-24));

        var t4 = InsertTicket(
            connection, transaction,
            "退货单状态不同步",
            "仓储系统显示已退货，财务系统仍是处理中。",
            "仓储", "normal", 0, 1, requester, null,
            seedTime.AddHours(-30), seedTime.AddHours(-30));
        InsertEvent(connection, transaction, t4, requester, "created", null, 0, null, 1, "创建工单", seedTime.AddHours(-30));

        var t5 = InsertTicket(
            connection, transaction,
            "权限申请缺少部门审批",
            "客服新同事的报销系统权限申请缺少部门审批人。",
            "客服", "high", 1, 2, requester, agent2,
            seedTime.AddHours(-48), seedTime.AddHours(-47));
        InsertEvent(connection, transaction, t5, requester, "created", null, 0, null, 1, "创建工单", seedTime.AddHours(-48));
        InsertEvent(connection, transaction, t5, agent2, "claim", 0, 1, 1, 2, "接单", seedTime.AddHours(-47));

        _ = admin; // 演示用管理员账号保留在库里，启动时没有额外动作。
        transaction.Commit();
    }

    private static long InsertUser(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string username,
        string displayName,
        string role,
        string passwordHash,
        string createdAt)
    {
        return Convert.ToInt64(Scalar(
            connection,
            transaction,
            """
            INSERT INTO users (username, display_name, role, password_hash, created_at)
            VALUES (@u, @d, @r, @p, @c);
            SELECT last_insert_rowid();
            """,
            ("@u", username), ("@d", displayName), ("@r", role),
            ("@p", passwordHash), ("@c", createdAt)));
    }

    private static long InsertTicket(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string title,
        string description,
        string team,
        string priority,
        int stage,
        int version,
        long createdBy,
        long? assigneeId,
        DateTime created,
        DateTime updated)
    {
        return Convert.ToInt64(Scalar(
            connection,
            transaction,
            """
            INSERT INTO tickets
                (title, description, team, priority, stage, version, created_by, assignee_id, created_at, updated_at)
            VALUES (@t, @d, @team, @p, @s, @v, @cb, @a, @c, @u);
            SELECT last_insert_rowid();
            """,
            ("@t", title), ("@d", description), ("@team", team), ("@p", priority),
            ("@s", stage), ("@v", version), ("@cb", createdBy), ("@a", assigneeId),
            ("@c", created.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("@u", updated.ToString("yyyy-MM-ddTHH:mm:ssZ"))));
    }

    private static void InsertEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long ticketId,
        long actorId,
        string action,
        int? fromStage,
        int toStage,
        int? versionBefore,
        int versionAfter,
        string detail,
        DateTime createdAt)
    {
        Exec(
            connection,
            transaction,
            """
            INSERT INTO ticket_events
                (ticket_id, actor_id, action, from_stage, to_stage, version_before, version_after, detail, created_at)
            VALUES (@t, @a, @action, @fs, @ts, @vb, @va, @d, @c)
            """,
            ("@t", ticketId), ("@a", actorId), ("@action", action),
            ("@fs", fromStage), ("@ts", toStage), ("@vb", versionBefore),
            ("@va", versionAfter), ("@d", detail),
            ("@c", createdAt.ToString("yyyy-MM-ddTHH:mm:ssZ")));
    }

    // ---------- 认证 ----------

    public User? Authenticate(string username, string password)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, username, display_name, role, password_hash FROM users WHERE username = @u";
        command.Parameters.AddWithValue("@u", username);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var hash = reader.GetString(4);
        if (!PasswordHasher.Verify(password, hash)) return null;
        return MapUser(reader);
    }

    public User? GetUserByUsername(string username)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, username, display_name, role FROM users WHERE username = @u";
        command.Parameters.AddWithValue("@u", username);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapUser(reader) : null;
    }

    public string CreateSession(long userId)
    {
        var token = TokenService.NewToken();
        var hash = TokenService.Hash(token);
        var now = NowIso();
        var expires = DateTime.UtcNow.AddHours(12).ToString("yyyy-MM-ddTHH:mm:ssZ");
        using var connection = Open();
        Exec(connection, null, "DELETE FROM sessions WHERE expires_at <= @n", ("@n", now));
        Exec(
            connection,
            null,
            "INSERT INTO sessions (token_hash, user_id, expires_at, created_at) VALUES (@h, @u, @e, @c)",
            ("@h", hash), ("@u", userId), ("@e", expires), ("@c", now));
        return token;
    }

    public User? UserFromToken(string token)
    {
        var hash = TokenService.Hash(token);
        var now = NowIso();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT u.id, u.username, u.display_name, u.role
            FROM sessions s
            JOIN users u ON u.id = s.user_id
            WHERE s.token_hash = @h AND s.expires_at > @n
            """;
        command.Parameters.AddWithValue("@h", hash);
        command.Parameters.AddWithValue("@n", now);
        using var reader = command.ExecuteReader();
        if (reader.Read()) return MapUser(reader);

        Exec(
            connection,
            null,
            "DELETE FROM sessions WHERE token_hash = @h AND expires_at <= @n",
            ("@h", hash), ("@n", now));
        return null;
    }

    public void DeleteSession(string token)
    {
        using var connection = Open();
        Exec(connection, null, "DELETE FROM sessions WHERE token_hash = @h",
            ("@h", TokenService.Hash(token)));
    }

    private static User MapUser(SqliteDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));

    // ---------- 工单 ----------

    public (TicketView Ticket, bool Replayed) CreateTicket(
        User user,
        TicketInput input,
        string? idempotencyKey)
    {
        var (title, description, team, priority) = ValidateTicketInput(input);
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is not null && (key.Length < 8 || key.Length > 80))
            throw new ApiException(400, "Idempotency-Key 长度需为 8-80 个字符");

        var requestHash = HashRequest(title, description, team, priority);
        using var connection = Open();

        if (key is not null)
        {
            var existing = FindIdempotency(connection, null, user.Id, key);
            if (existing is not null)
                return ReplayedTicket(connection, existing.Value, requestHash);
        }

        using var transaction = connection.BeginTransaction();
        try
        {
            var now = NowIso();
            var ticketId = InsertTicket(
                connection, transaction, title, description, team, priority,
                0, 1, user.Id, null, DateTime.UtcNow, DateTime.UtcNow);
            InsertEvent(
                connection, transaction, ticketId, user.Id, "created",
                null, 0, null, 1, "创建工单", DateTime.UtcNow);

            if (key is not null)
            {
                Exec(
                    connection,
                    transaction,
                    """
                    INSERT INTO idempotency_keys (idem_key, user_id, request_hash, ticket_id, created_at)
                    VALUES (@k, @u, @h, @t, @c)
                    """,
                    ("@k", key), ("@u", user.Id), ("@h", requestHash),
                    ("@t", ticketId), ("@c", now));
            }

            var ticket = LoadTicket(connection, transaction, ticketId)
                ?? throw new ApiException(500, "创建后读取工单失败");
            transaction.Commit();
            return (ticket, false);
        }
        catch (SqliteException error) when (key is not null && error.SqliteErrorCode == 19)
        {
            try { transaction.Rollback(); } catch { /* 已经回滚时忽略 */ }
            var existing = FindIdempotency(connection, null, user.Id, key);
            if (existing is null) throw;
            return ReplayedTicket(connection, existing.Value, requestHash);
        }
    }

    private static (TicketView Ticket, bool Replayed) ReplayedTicket(
        SqliteConnection connection,
        (string RequestHash, long TicketId) existing,
        string requestHash)
    {
        if (existing.RequestHash != requestHash)
            throw new ApiException(409, "这个幂等键已经用于不同的请求内容");
        var ticket = LoadTicket(connection, null, existing.TicketId)
            ?? throw new ApiException(404, "幂等键对应的工单不存在");
        return (ticket, true);
    }

    private static (string RequestHash, long TicketId)? FindIdempotency(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long userId,
        string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT request_hash, ticket_id FROM idempotency_keys WHERE user_id = @u AND idem_key = @k";
        command.Parameters.AddWithValue("@u", userId);
        command.Parameters.AddWithValue("@k", key);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return (reader.GetString(0), reader.GetInt64(1));
    }

    private static (string Title, string Description, string Team, string Priority) ValidateTicketInput(
        TicketInput input)
    {
        var title = (input.Title ?? "").Trim();
        if (title.Length < 4 || title.Length > 120)
            throw new ApiException(400, "标题长度需为 4-120 个字符");
        var description = (input.Description ?? "").Trim();
        if (description.Length > 2000)
            throw new ApiException(400, "描述不能超过 2000 个字符");
        var team = (input.Team ?? "").Trim();
        if (!AllowedTeams.Contains(team))
            throw new ApiException(400, "部门只能是仓储、财务或客服");
        var priority = (input.Priority ?? "normal").Trim();
        if (!AllowedPriorities.Contains(priority))
            throw new ApiException(400, "优先级只能是 low、normal 或 high");
        return (title, description, team, priority);
    }

    private static string HashRequest(string title, string description, string team, string priority)
    {
        var text = $"{title}\n{description}\n{team}\n{priority}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public TicketView GetTicket(User user, long ticketId)
    {
        using var connection = Open();
        var ticket = LoadTicket(connection, null, ticketId)
            ?? throw new ApiException(404, "工单不存在");
        if (user.Role == "requester" && ticket.CreatedBy != user.Id)
            throw new ApiException(404, "工单不存在");
        return ticket;
    }

    public TicketPage ListTickets(User user, TicketQuery query)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        using var connection = Open();
        var (items, total) = QueryTickets(connection, user, query, pageSize, (page - 1) * pageSize);
        return new TicketPage(items, total, page, pageSize);
    }

    private static (List<TicketView> Items, int Total) QueryTickets(
        SqliteConnection connection,
        User user,
        TicketQuery query,
        int? limit,
        int offset)
    {
        if (query.Stage is not null && query.Stage is not (0 or 1 or 2))
            throw new ApiException(400, "状态参数不正确");
        var team = string.IsNullOrWhiteSpace(query.Team) ? null : query.Team.Trim();
        if (team is not null && !AllowedTeams.Contains(team))
            throw new ApiException(400, "部门参数不正确");
        var priority = string.IsNullOrWhiteSpace(query.Priority) ? null : query.Priority.Trim();
        if (priority is not null && !AllowedPriorities.Contains(priority))
            throw new ApiException(400, "优先级参数不正确");

        var where = new List<string>();
        var args = new List<(string Name, object? Value)>();
        if (user.Role == "requester")
        {
            where.Add("t.created_by = @me");
            args.Add(("@me", user.Id));
        }
        if (query.Mine)
        {
            where.Add("t.assignee_id = @me");
            if (!args.Any(item => item.Name == "@me"))
                args.Add(("@me", user.Id));
        }
        if (query.Stage is not null)
        {
            where.Add("t.stage = @stage");
            args.Add(("@stage", query.Stage));
        }
        if (team is not null)
        {
            where.Add("t.team = @team");
            args.Add(("@team", team));
        }
        if (priority is not null)
        {
            where.Add("t.priority = @priority");
            args.Add(("@priority", priority));
        }
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var keyword = query.Q.Trim();
            where.Add("(instr(lower(t.title), lower(@q)) > 0 OR instr(lower(t.description), lower(@q)) > 0)");
            args.Add(("@q", keyword));
        }
        var whereSql = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);

        var total = Convert.ToInt32(Scalar(
            connection, null, $"SELECT COUNT(*) FROM tickets t{whereSql}", args.ToArray()));

        using var command = connection.CreateCommand();
        var sql = new StringBuilder();
        sql.Append(
            """
            SELECT t.id, t.title, t.description, t.team, t.priority, t.stage, t.version,
                   t.created_by, cu.display_name AS created_by_name,
                   t.assignee_id, au.display_name AS assignee_name,
                   t.created_at, t.updated_at
            FROM tickets t
            JOIN users cu ON cu.id = t.created_by
            LEFT JOIN users au ON au.id = t.assignee_id
            """);
        sql.Append(whereSql);
        sql.Append(" ORDER BY t.id DESC");
        if (limit is not null)
        {
            sql.Append(" LIMIT @limit OFFSET @offset");
            command.Parameters.AddWithValue("@limit", limit.Value);
            command.Parameters.AddWithValue("@offset", offset);
        }
        command.CommandText = sql.ToString();
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        var items = new List<TicketView>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) items.Add(MapTicket(reader));
        return (items, total);
    }

    public TicketView ApplyAction(User user, long ticketId, string? action, int? version)
    {
        if (user.Role == "requester")
            throw new ApiException(403, "申请人不能推进工单");
        if (string.IsNullOrWhiteSpace(action))
            throw new ApiException(400, "缺少 action");
        if (version is null or <= 0)
            throw new ApiException(400, "缺少 version");

        var actionName = action.Trim().ToLowerInvariant();
        if (actionName is not ("claim" or "resolve" or "reopen"))
            throw new ApiException(400, "未知动作");

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var ticket = LoadTicket(connection, transaction, ticketId)
            ?? throw new ApiException(404, "工单不存在");
        if (ticket.Version != version)
            throw new ApiException(409, "工单版本已变化，请刷新后重试");

        int toStage;
        long? assigneeId = ticket.AssigneeId;
        string detail;
        switch (actionName)
        {
            case "claim":
                if (ticket.Stage != 0)
                    throw new ApiException(409, "只有待接单的工单可以接单");
                toStage = 1;
                assigneeId = user.Id;
                detail = "接单";
                break;
            case "resolve":
                if (ticket.Stage != 1)
                    throw new ApiException(409, "只有处理中的工单可以办结");
                if (user.Role != "admin" && ticket.AssigneeId != user.Id)
                    throw new ApiException(403, "只有负责人或管理员可以办结");
                toStage = 2;
                detail = "办结";
                break;
            default: // reopen
                if (ticket.Stage != 2)
                    throw new ApiException(409, "只有已办结的工单可以重开");
                toStage = 1;
                detail = "重开";
                break;
        }

        var rows = Exec(
            connection,
            transaction,
            """
            UPDATE tickets
            SET stage = @s, version = version + 1, assignee_id = @a, updated_at = @u
            WHERE id = @id AND version = @v
            """,
            ("@s", toStage), ("@a", assigneeId), ("@u", NowIso()),
            ("@id", ticketId), ("@v", version));
        if (rows == 0)
            throw new ApiException(409, "工单版本已变化，请刷新后重试");

        InsertEvent(
            connection, transaction, ticketId, user.Id, actionName,
            ticket.Stage, toStage, ticket.Version, ticket.Version + 1, detail, DateTime.UtcNow);
        transaction.Commit();

        return LoadTicket(connection, null, ticketId)
            ?? throw new ApiException(500, "更新后读取工单失败");
    }

    private static TicketView? LoadTicket(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long ticketId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT t.id, t.title, t.description, t.team, t.priority, t.stage, t.version,
                   t.created_by, cu.display_name AS created_by_name,
                   t.assignee_id, au.display_name AS assignee_name,
                   t.created_at, t.updated_at
            FROM tickets t
            JOIN users cu ON cu.id = t.created_by
            LEFT JOIN users au ON au.id = t.assignee_id
            WHERE t.id = @id
            """;
        command.Parameters.AddWithValue("@id", ticketId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapTicket(reader) : null;
    }

    private static TicketView MapTicket(SqliteDataReader reader)
    {
        return new TicketView(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.GetInt64(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetInt64(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetString(11),
            reader.GetString(12));
    }

    public List<TicketEvent> ListEvents(User user, long ticketId)
    {
        GetTicket(user, ticketId); // 先做权限和存在性检查
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT e.id, e.ticket_id, e.actor_id, u.display_name, e.action,
                   e.from_stage, e.to_stage, e.version_before, e.version_after,
                   e.detail, e.created_at
            FROM ticket_events e
            JOIN users u ON u.id = e.actor_id
            WHERE e.ticket_id = @id
            ORDER BY e.id
            """;
        command.Parameters.AddWithValue("@id", ticketId);
        var events = new List<TicketEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new TicketEvent(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.GetString(9),
                reader.GetString(10)));
        }
        return events;
    }

    public AuditPage ListAudit(User user, int page, int pageSize)
    {
        if (user.Role != "admin")
            throw new ApiException(403, "只有管理员可以查看全局审计");
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        using var connection = Open();
        var total = Convert.ToInt32(Scalar(connection, null, "SELECT COUNT(*) FROM ticket_events"));

        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT e.id, e.ticket_id, t.title, e.actor_id, u.display_name, e.action,
                   e.from_stage, e.to_stage, e.version_before, e.version_after,
                   e.detail, e.created_at
            FROM ticket_events e
            JOIN tickets t ON t.id = e.ticket_id
            JOIN users u ON u.id = e.actor_id
            ORDER BY e.id DESC
            LIMIT @limit OFFSET @offset
            """;
        command.Parameters.AddWithValue("@limit", pageSize);
        command.Parameters.AddWithValue("@offset", (page - 1) * pageSize);
        var items = new List<AuditEvent>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new AuditEvent(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.GetString(10),
                reader.GetString(11)));
        }
        return new AuditPage(items, total, page, pageSize);
    }

    public List<Article> SearchArticles(string? q)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var keyword = q?.Trim();
        if (string.IsNullOrEmpty(keyword))
        {
            command.CommandText = "SELECT code, keyword, advice FROM articles ORDER BY code";
        }
        else
        {
            command.CommandText =
                "SELECT code, keyword, advice FROM articles WHERE instr(@q, keyword) > 0 ORDER BY code";
            command.Parameters.AddWithValue("@q", keyword);
        }
        var articles = new List<Article>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            articles.Add(new Article(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return articles;
    }

    public Stats GetStats(User user)
    {
        using var connection = Open();
        var where = user.Role == "requester" ? " WHERE created_by = @me" : "";
        var args = user.Role == "requester"
            ? new[] { ("@me", (object?)user.Id) }
            : Array.Empty<(string, object?)>();

        var stages = new int[3];
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT stage, COUNT(*) FROM tickets{where} GROUP BY stage";
            foreach (var (name, value) in args)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var stage = reader.GetInt32(0);
                if (stage is >= 0 and <= 2) stages[stage] = reader.GetInt32(1);
            }
        }

        var byTeam = AllowedTeams.ToDictionary(team => team, _ => 0);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT team, COUNT(*) FROM tickets{where} GROUP BY team";
            foreach (var (name, value) in args)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            while (reader.Read()) byTeam[reader.GetString(0)] = reader.GetInt32(1);
        }

        return new Stats(stages.Sum(), stages[0], stages[1], stages[2], byTeam);
    }

    public string ExportCsv(User user, TicketQuery query)
    {
        if (user.Role == "requester")
            throw new ApiException(403, "只有客服或管理员可以导出");
        using var connection = Open();
        var (items, _) = QueryTickets(connection, user, query, null, 0);

        var builder = new StringBuilder();
        builder.Append('\uFEFF');
        builder.AppendLine("ID,标题,描述,部门,优先级,状态,版本,负责人,创建人,创建时间,更新时间");
        foreach (var item in items)
        {
            builder.AppendLine(string.Join(",", new[]
            {
                item.Id.ToString(),
                Csv(item.Title),
                Csv(item.Description),
                Csv(item.Team),
                Csv(PriorityLabel(item.Priority)),
                Csv(StageLabel(item.Stage)),
                item.Version.ToString(),
                Csv(item.AssigneeName ?? ""),
                Csv(item.CreatedByName),
                Csv(item.CreatedAt),
                Csv(item.UpdatedAt),
            }));
        }
        return builder.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    public static string StageLabel(int stage) => stage switch
    {
        0 => "待接单",
        1 => "处理中",
        2 => "已办结",
        _ => stage.ToString(),
    };

    public static string PriorityLabel(string priority) => priority switch
    {
        "low" => "低",
        "normal" => "普通",
        "high" => "高",
        _ => priority,
    };
}
