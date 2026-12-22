using System.Data;
using System.Data.Common;

namespace FormBuilder;

/// <summary>
/// 執行時編輯視窗上的明細清單（唯讀 DataGridView）：依關聯欄位（編輯視窗欄位 = 明細欄位）列出目前這筆的明細。
/// 單頭編輯視窗（RecordNavigatorDialog）與單身編輯視窗（RecordEditDialog）共用
/// </summary>
public class EditListView
{
    /// <summary>沒設關聯欄位時最多列出幾筆，避免一次把整張大表讀進來</summary>
    private const int MaxRowsWithoutLink = 1000;

    private readonly EditListDefinition list;
    private readonly string connectionString;
    /// <summary>清單的定義（資料表、欄位、關聯）</summary>
    public EditListDefinition Definition => list;
    public DataGridView Grid { get; }
    /// <summary>加到畫面上的是這個圓角外框（Grid 在裡面）</summary>
    public Control Host { get; }

    /// <summary>上層清單（定義的「上層清單」）：有的話，關聯欄位的左邊取上層清單選取那一列的值；null = 取編輯視窗目前這筆</summary>
    private EditListView parent;
    /// <summary>以這個清單為上層清單的明細清單：點這個清單的一列時跟著重新載入</summary>
    private readonly List<EditListView> children = new();
    /// <summary>上次帶給下層清單的那一列（同一列不用重新查）</summary>
    private DataRow lastParentRow;
    /// <summary>上次載入用的取值方式（自訂按鈕執行 SQL 後重新載入用）</summary>
    private Func<string, object> lastValueOf;

    public EditListView(EditListDefinition definition, string connectionString)
    {
        list = definition;
        this.connectionString = connectionString;
        Grid = new DataGridView
        {
            Bounds = new Rectangle(list.X, list.Y, Math.Max(list.Width, EditListBox.MinWidth), Math.Max(list.Height, EditListBox.MinHeight)),
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoGenerateColumns = false,
            BackgroundColor = SystemColors.Window,
        };
        GridCells.ApplyGridLines(Grid);
        // 欄位依「輸入方式」顯示：下拉選單顯示選項文字、勾選框顯示打勾、日期依格式顯示
        foreach (var c in list.Columns.Where(GridCells.ShownInGrid))
        {
            var col = GridCells.CreateColumn(c, connectionString);
            col.SortMode = DataGridViewColumnSortMode.Automatic;
            Grid.Columns.Add(col);
        }
        Grid.DataError += (s, e) =>
        {
            e.ThrowException = false;                            // 瀏覽時：格式不符的值顯示空白
            if (editing && !GridCells.IgnoreDisplayError(Grid, e) && e.Context.HasFlag(DataGridViewDataErrorContexts.Commit)
                && !GridCells.IsUnlistedComboValue(Grid, e))
                MessageBox.Show($"第 {e.RowIndex + 1} 列「{Grid.Columns[e.ColumnIndex].HeaderText}」的格式不正確。", "提醒");
        };
        GridCells.HookThousands(Grid);                               // 金額欄位顯示千分號
        GridCells.ApplyHeaderColors(Grid, list.HeaderBackColor, list.HeaderForeColor);
        GridCells.HookHeaderGroups(Grid, list.HeaderGroupBackColor); // 有群組標題時顯示兩層標題
        // 輸入中：欄位的執行後動作（@名稱 先取同一列，再取編輯視窗上的欄位）
        GridCells.HookAfterSelect(Grid, connectionString, name => MasterValueOf?.Invoke(name));
        // SQL 清單：設了執行後動作的欄位可以輸入，離開格子就執行（其他欄位唯讀）
        if (list.IsSqlList) GridCells.EnableAfterSelectColumns(Grid);
        if (list.FillColumns) GridCells.ApplyFill(Grid);            // 欄寬依比例填滿整個清單
        else if (list.AutoFitColumns) GridCells.HookAutoFit(Grid); // 列出明細後欄寬依內容調整
        Host = RoundedGridHost.Wrap(Grid);
        // 載入後不要自動選第一列：使用者自己點選的才算「選取」（列印選取的資料時用）
        Grid.DataBindingComplete += (s, e) => Grid.ClearSelection();
        // 點選一列：下層清單列出這一列的明細
        Grid.SelectionChanged += (s, e) => ReloadChildren(force: false);
        // 資料有變動（重新載入、輸入、刪除）就通知（執行後動作重算）
        Grid.DataSourceChanged += (s, e) =>
        {
            if (Grid.DataSource is DataTable table)
            {
                table.ColumnChanged += (s2, e2) => Changed?.Invoke(this);
                table.RowChanged += (s2, e2) => { if (e2.Action is DataRowAction.Add or DataRowAction.Delete or DataRowAction.Rollback) Changed?.Invoke(this); };
                table.RowDeleted += (s2, e2) => Changed?.Invoke(this);
            }
            Changed?.Invoke(this);
        };
    }

    /// <summary>
    /// 依定義的「上層清單」（資料表名稱）把清單串起來；找不到、指到自己或繞成一圈的不串（照舊依編輯視窗目前這筆列出）。
    /// 建好所有清單、還沒 Reload 前呼叫
    /// </summary>
    public static void Connect(IList<EditListView> views)
    {
        foreach (var view in views)
        {
            string name = view.list.ParentList?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            var parent = views.FirstOrDefault(v => v != view && v.list.TableName.Equals(name, StringComparison.OrdinalIgnoreCase));
            bool loop = false;
            for (var p = parent; p != null && !loop; p = p.parent) loop = p == view;
            if (parent == null || loop) continue;
            view.parent = parent;
            parent.children.Add(view);
        }
    }

    /// <summary>
    /// 清單的「雙擊開啟畫面」：雙擊一列開啟設定的畫面，傳入參數的 @名稱 先取那一列的值，清單上沒有的交給 fallback（視窗上的欄位、目前這筆）。
    /// 沒設定畫面就不動作
    /// </summary>
    public void HookOpenForm(string sourcePath, IWin32Window owner, Func<string, object> fallback, string connectionString)
    {
        // 自訂按鈕欄位：執行SQL、開啟畫面用那一列的值，SQL 執行成功後重新載入清單
        GridCells.HookCustomColumns(Grid, (c, row) =>
        {
            if (c.IsLink && editing) return;                 // 「點擊開啟」：輸入明細時點格子是要輸入
            bool? done = ButtonRunner.RunRowButton(c.Button, row, fallback, sourcePath, owner, connectionString);
            if (done == null) MessageBox.Show("明細清單上的按鈕只能用「執行SQL」、「開啟畫面」或「列印報表」。", "提醒");
            else if (done == true) Reload(lastValueOf);
        }, connectionString);
        // 輸入方式 = 開窗選取：輸入明細時「…」或 F4 開選取視窗，選的值帶回同一列
        GridCells.HookPickers(Grid, fallback, sourcePath, owner, connectionString);
        var button = ButtonRunner.ListOpenButton(list, list.Title ?? list.TableName);   // 含「依條件開啟」：依雙擊那一列的值選畫面
        if (button == null) return;
        Grid.CellDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0 || Grid.Rows[e.RowIndex].DataBoundItem is not DataRowView view) return;
            if (GridCells.LinkOf(Grid, e.ColumnIndex) != null) return;   // 「點擊開啟」的欄位點一下就開了
            var row = view.Row;
            ButtonRunner.OpenForm(button, sourcePath, owner, name => row.Table.Columns.Contains(name) ? row[name] : fallback(name),
                                  connectionString: connectionString);
        };
    }

    // ================= 新增、修改單頭時直接輸入明細 =================

    /// <summary>輸入中（編輯視窗新增、修改）：清單可以新增、修改、刪除明細，按確定時跟單頭一起存</summary>
    private bool editing;

    /// <summary>編輯視窗上的欄位值（新增明細的預設值、執行後動作的 @名稱）</summary>
    public Func<string, object> MasterValueOf { get; set; }

    /// <summary>編輯視窗上的欄位改了：公式用到視窗欄位的明細，每一列重算（輸入中才算）</summary>
    public void RecalcFromMaster()
    {
        if (editing && Grid.DataSource is DataTable table) GridCells.RecalcRows(table, list.Columns, name => MasterValueOf?.Invoke(name));
    }

    /// <summary>
    /// 輸入中可以改這個清單：資料表清單（沒有上層清單、有設關聯欄位）可以新增、修改、刪除明細；
    /// SQL 清單設了「存回資料表」只能修改既有的列（存回那張表）
    /// </summary>
    public bool Editable => TableEditable || list.IsInlineEditSqlList;

    /// <summary>資料表清單可以直接輸入明細：不是 SQL 清單、沒有上層清單、有設關聯欄位</summary>
    private bool TableEditable => !list.IsSqlList && parent == null && list.Links.Count > 0;

    private DataTable EditTable => Grid.DataSource as DataTable;

    private bool IsLinkColumn(string column) => list.Links.Any(l => l.Detail.Equals(column, StringComparison.OrdinalIgnoreCase));

    /// <summary>進入 / 離開輸入：輸入中清單可以新增、修改、刪除（只顯示、自動編號、JOIN、公式、關聯欄位不能輸入）</summary>
    public void SetEditing(bool on)
    {
        if (list.IsInlineEditSqlList)
        {
            SetSqlEditing(on);
            return;
        }
        if (!Editable) return;
        editing = on;
        if (on && EditTable == null) Load(lastValueOf ?? (_ => null));   // 新增中關聯欄位還沒有值：載入空的清單（只要欄位）
        Grid.ReadOnly = !on;
        Grid.AllowUserToAddRows = on && EditTable != null;
        Grid.AllowUserToDeleteRows = on;
        Grid.RowHeadersVisible = on;                             // 輸入中點列首選取整列，按 Delete 刪除
        Grid.SelectionMode = on ? DataGridViewSelectionMode.RowHeaderSelect : DataGridViewSelectionMode.FullRowSelect;
        foreach (DataGridViewColumn col in Grid.Columns)
            if (col.Tag is GridColumnDefinition c && (c.NoEntry || c.IsIdentity || c.IsJoin || c.IsCustom || c.HasFormula || IsLinkColumn(c.Column)))
                col.ReadOnly = true;
    }

    /// <summary>結束正在輸入的格子，拿掉最後那一列什麼都沒填的新增列；回傳有異動的列</summary>
    private List<DataRow> PendingRows()
    {
        if (!editing || EditTable is not { } table) return new List<DataRow>();
        Grid.EndEdit();
        if (Grid.BindingContext?[table] is CurrencyManager cm) cm.EndCurrentEdit();
        foreach (var r in table.Rows.Cast<DataRow>().Where(r => r.RowState == DataRowState.Added).ToList())
            if (list.Columns.Where(c => !c.IsIdentity && !IsLinkColumn(c.Column) && table.Columns.Contains(c.Column))
                            .All(c => r[c.Column] == DBNull.Value || r[c.Column] is string s && s.Trim() == ""))
                table.Rows.Remove(r);
        return table.Rows.Cast<DataRow>().Where(r => r.RowState != DataRowState.Unchanged).ToList();
    }

    // ================= SQL 清單「存回資料表」：修改時直接改清單上的欄位 =================

    /// <summary>一張存回資料表：資料表、欄位結構、主鍵對應（清單欄位, 資料表欄位）的設定文字</summary>
    private sealed record SqlTarget(string FullTable, string Table, List<GridColumnDefinition> Columns, string KeyText)
    {
        /// <summary>主鍵對應用到的清單欄位與資料表欄位（沒設主鍵對應時是資料表的主鍵）</summary>
        public IEnumerable<string> KeyNames() =>
            GridDefinition.ParseLinks(KeyText ?? "").SelectMany(p => new[] { p.Master, p.Detail })
                .Concat(Columns.Where(c => c.IsKey).Select(c => c.Column));
    }

    /// <summary>存回資料表（讀資料表結構一次後記住）；第一張表沒在括號裡寫主鍵對應時用「主鍵對應」屬性</summary>
    private List<SqlTarget> sqlTargets;

    private List<SqlTarget> SqlTargets()
    {
        if (sqlTargets != null) return sqlTargets;
        var d = DbDialect.Of(connectionString);
        var targets = new List<SqlTarget>();
        var entries = SqlListEdit.ParseTargets(list.EditTable);
        for (int i = 0; i < entries.Count; i++)
        {
            var (tableText, keyText) = entries[i];
            var (schema, table) = SqlListEdit.ResolveTable(connectionString, tableText);
            targets.Add(new SqlTarget(d.Table(schema, table), table, SqlListEdit.Columns(connectionString, schema, table),
                                      keyText ?? (i == 0 ? list.EditKeyText : null)));
        }
        return sqlTargets = targets;
    }

    /// <summary>
    /// 可以改的欄位，以及每個欄位存回哪一張表：欄位屬於第一張有同名欄位的存回資料表；
    /// 任何一張表的主鍵 / 主鍵對應用到的欄位、自動編號、timestamp 不能改；有設「可修改的欄位」就只開放那幾個
    /// </summary>
    private Dictionary<string, SqlTarget> SqlEditableColumns()
    {
        var targets = SqlTargets();
        var keyNames = targets.SelectMany(t => t.KeyNames()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var only = (list.InlineEditColumns ?? "").Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                 .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, SqlTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
            foreach (var c in t.Columns.Where(c => !c.NoEntry && !c.IsIdentity && !keyNames.Contains(c.Column) && (only.Count == 0 || only.Contains(c.Column))))
                owners.TryAdd(c.Column, t);
        return owners;
    }

    /// <summary>這次輸入可以改的欄位 → 存回哪一張表（進入輸入時算好）</summary>
    private Dictionary<string, SqlTarget> sqlEditable = new(StringComparer.OrdinalIgnoreCase);

    private void SetSqlEditing(bool on)
    {
        editing = on;
        sqlEditable = new Dictionary<string, SqlTarget>(StringComparer.OrdinalIgnoreCase);
        if (on)
        {
            try
            {
                sqlEditable = SqlEditableColumns();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"清單「{list.Title ?? list.TableName}」不能直接修改：{ex.Message}", "提醒");
            }
        }
        ApplySqlEditable();
    }

    /// <summary>依 sqlEditable 開放格子：可以改的淡黃底，其他唯讀；不能新增、刪除列</summary>
    private void ApplySqlEditable()
    {
        bool any = editing && sqlEditable.Count > 0;
        Grid.AllowUserToAddRows = false;
        Grid.AllowUserToDeleteRows = false;
        Grid.ReadOnly = !any && !list.Columns.Any(GridCells.HasAfterSelect);
        foreach (DataGridViewColumn col in Grid.Columns)
        {
            bool can = any && sqlEditable.ContainsKey(col.DataPropertyName);
            if (col.Tag is GridColumnDefinition c && GridCells.HasAfterSelect(c)) continue;   // 執行後動作的欄位照原本的設定
            col.ReadOnly = !can;
            col.DefaultCellStyle.BackColor = can ? Color.LightYellow : Color.Empty;
            if (can && EditTable is { } t && t.Columns.Contains(col.DataPropertyName)) t.Columns[col.DataPropertyName].ReadOnly = false;
        }
    }

    /// <summary>要寫回資料庫的一筆：哪張表、主鍵對應與那一列的值、要改的欄位與新值</summary>
    private sealed record SqlUpdate(SqlTarget Target, List<(string List, string Table)> Keys, DataRow KeyRow, Dictionary<string, object> Values);

    /// <summary>
    /// 把改過的列整理成每張表、每一筆（依主鍵）要 UPDATE 的欄位。同一筆被好幾列共用（例如表頭的日期）時合併；
    /// 同一次修改裡改成不同的值就丟例外，請使用者改成一致
    /// </summary>
    private List<SqlUpdate> PlanSqlUpdates(List<DataRow> changed)
    {
        var table = EditTable;
        var updates = new List<SqlUpdate>();
        foreach (var target in sqlEditable.Values.Distinct())
        {
            var keys = SqlListEdit.Keys(target.KeyText, target.Columns, table);
            var byKey = new Dictionary<string, SqlUpdate>();
            foreach (var row in changed.Where(r => r.RowState == DataRowState.Modified))
            {
                var cols = table.Columns.Cast<DataColumn>().Where(c => sqlEditable.TryGetValue(c.ColumnName, out var owner) && owner == target
                    && !Equals(row[c, DataRowVersion.Original], row[c, DataRowVersion.Current])).ToList();
                if (cols.Count == 0) continue;
                var keyValues = keys.Select(k => row[k.List]).ToList();
                if (keyValues.Any(v => v == DBNull.Value))
                    throw new InvalidOperationException($"第 {table.Rows.IndexOf(row) + 1} 列在「{target.Table}」的主鍵（{string.Join("、", keys.Select(k => k.List))}）是空的，找不到要修改的那一筆。");
                string keyText = string.Join("\u0001", keyValues.Select(v => Convert.ToString(v)));
                if (!byKey.TryGetValue(keyText, out var update))
                    byKey[keyText] = update = new SqlUpdate(target, keys, row, new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase));
                foreach (var c in cols)
                {
                    object value = row[c];
                    if (update.Values.TryGetValue(c.ColumnName, out var other) && !Equals(other, value))
                        throw new InvalidOperationException(
                            $"「{target.Table}」{string.Join("、", keys.Select((k, i) => $"{k.List} = {keyValues[i]}"))} 的「{c.ColumnName}」"
                          + $"在這次修改裡被改成不同的值（{Convert.ToString(other)}、{Convert.ToString(value)}）。同一筆共用這個欄位，請改成一樣的值再存。");
                    update.Values[c.ColumnName] = value;
                }
            }
            updates.AddRange(byKey.Values);
        }
        return updates;
    }

    /// <summary>SQL 清單上改過的列：每個欄位 UPDATE 回它所屬的存回資料表，用主鍵對應找那一筆，要剛好一筆；同一個交易</summary>
    private int SaveSqlEdits(List<DataRow> changed)
    {
        var updates = PlanSqlUpdates(changed);
        if (updates.Count == 0) return 0;
        var d = DbDialect.Of(connectionString);
        using var conn = d.Open(connectionString);
        using var tran = conn.BeginTransaction();
        foreach (var u in updates)
        {
            using var cmd = d.CreateCommand(conn);
            cmd.Transaction = tran;
            var sets = new List<string>();
            foreach (var (column, value) in u.Values)
            {
                d.AddParam(cmd, $"v{sets.Count}", value ?? DBNull.Value);
                sets.Add($"{d.Quote(column)} = {d.Param($"v{sets.Count}")}");
            }
            // 主鍵用那一列的值找（主鍵對應用到的欄位不開放修改）
            cmd.CommandText = $"UPDATE {u.Target.FullTable} SET {string.Join(", ", sets)} WHERE " + SqlListEdit.Where(d, cmd, u.Keys, u.KeyRow);
            int n = cmd.ExecuteNonQuery();
            if (n == 0) throw new InvalidOperationException($"在「{u.Target.Table}」找不到要修改的那一筆（可能已被其他人刪除，或主鍵對應不對）。");
            if (n > 1) throw new InvalidOperationException($"主鍵對應在「{u.Target.Table}」對到 {n} 筆，沒有存檔，請檢查「存回資料表」的主鍵對應。");
        }
        tran.Commit();
        EditTable.AcceptChanges();
        return updates.Count;
    }

    /// <summary>存檔前的檢查：沒有主鍵不能改、刪；顯示在清單上、不允許 NULL 的欄位要填；有問題時提醒並回傳 false</summary>
    public bool ValidatePending()
    {
        var changed = PendingRows();
        if (changed.Count == 0) return true;
        string name = $"明細「{list.Title ?? list.TableName}」";
        if (list.IsInlineEditSqlList)
        {
            // 先確認找得到每一列要存回的那一筆（主鍵對應的欄位都在 SQL 查詢結果裡）、共用的欄位沒有改成不同的值
            try
            {
                PlanSqlUpdates(changed);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"{name}不能存檔：{ex.Message}", "提醒");
                return false;
            }
        }
        if (!list.Columns.Any(c => c.IsKey && !c.IsJoin) && changed.Any(r => r.RowState is DataRowState.Modified or DataRowState.Deleted))
        {
            MessageBox.Show($"{name}沒有設定主鍵，只能新增明細，不能修改或刪除。請按「取消」放棄修改的部分。", "提醒");
            return false;
        }
        foreach (var r in changed.Where(r => r.RowState != DataRowState.Deleted))
        {
            var empty = list.Columns.FirstOrDefault(c => c.Visible && !c.IsNullable && !c.IsIdentity && !c.NoEntry && !c.IsJoin && !c.ScreenOnly
                                                      && !IsLinkColumn(c.Column) && r.Table.Columns.Contains(c.Column) && r[c.Column] == DBNull.Value);
            if (empty != null)
            {
                MessageBox.Show($"{name}第 {r.Table.Rows.IndexOf(r) + 1} 列請輸入「{empty.Header ?? empty.Column}」。", "提醒");
                Grid.Focus();
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 單頭存好後存明細：新增的列帶入關聯欄位（masterValueOf 取單頭的值）後 INSERT、改過的 UPDATE、刪掉的 DELETE，同一個交易，
    /// 失敗就全部不變（清單上的輸入還在）。回傳異動筆數；失敗時丟例外
    /// </summary>
    public int SavePending(Func<string, object> masterValueOf)
    {
        var changed = PendingRows();
        if (changed.Count == 0) return 0;
        if (list.IsInlineEditSqlList) return SaveSqlEdits(changed);
        var table = EditTable;
        foreach (var r in changed.Where(r => r.RowState == DataRowState.Added))
            foreach (var (master, detail) in list.Links)
                if (table.Columns.Contains(detail)) r[detail] = masterValueOf(master) ?? DBNull.Value;
        var d = DbDialect.Of(connectionString);
        var keys = list.Columns.Where(c => c.IsKey && !c.IsJoin).ToList();
        // 寫得回資料表的欄位：本身資料表的欄位（JOIN、畫面欄位、自訂欄位不寫）
        var own = list.Columns.Where(c => !c.IsJoin && !c.ScreenOnly && !c.IsCustom && !c.IsIdentity && table.Columns.Contains(c.Column)).ToList();
        string tableName = list.FullTableName(d);
        using var conn = d.Open(connectionString);
        using var tran = conn.BeginTransaction();
        foreach (var r in changed)
        {
            using var cmd = d.CreateCommand(conn);
            cmd.Transaction = tran;
            switch (r.RowState)
            {
                case DataRowState.Added:
                {
                    // 空值不寫，讓資料庫預設值生效；關聯欄位一定要寫
                    var cols = own.Where(c => IsLinkColumn(c.Column) || (c.Saves && r[c.Column] != DBNull.Value)).ToList();
                    for (int i = 0; i < cols.Count; i++) d.AddParam(cmd, $"p{i}", r[cols[i].Column]);
                    cmd.CommandText = $"INSERT INTO {tableName} ({string.Join(", ", cols.Select(c => d.Quote(c.Column)))}) "
                                    + $"VALUES ({string.Join(", ", cols.Select((c, i) => d.Param($"p{i}")))})";
                    break;
                }
                case DataRowState.Modified:
                {
                    var cols = own.Where(c => c.Saves && !c.IsKey && !IsLinkColumn(c.Column)).ToList();
                    if (cols.Count == 0) continue;
                    for (int i = 0; i < cols.Count; i++) d.AddParam(cmd, $"p{i}", r[cols[i].Column]);
                    cmd.CommandText = $"UPDATE {tableName} SET {string.Join(", ", cols.Select((c, i) => $"{d.Quote(c.Column)} = {d.Param($"p{i}")}"))} "
                                    + "WHERE " + OriginalKeyCondition(d, cmd, r, keys);
                    break;
                }
                case DataRowState.Deleted:
                    cmd.CommandText = $"DELETE FROM {tableName} WHERE " + OriginalKeyCondition(d, cmd, r, keys);
                    break;
            }
            cmd.ExecuteNonQuery();
        }
        tran.Commit();
        return changed.Count;
    }

    private static string OriginalKeyCondition(DbDialect d, DbCommand cmd, DataRow row, List<GridColumnDefinition> keys)
    {
        var conditions = new List<string>();
        for (int i = 0; i < keys.Count; i++)
        {
            conditions.Add($"{d.Quote(keys[i].Column)} = {d.Param($"k{i}")}");
            d.AddParam(cmd, $"k{i}", row[keys[i].Column, DataRowVersion.Original]);
        }
        return string.Join(" AND ", conditions);
    }

    /// <summary>可以輸入的清單資料：公式欄位跟著重算、新增的列先帶入預設值</summary>
    private void PrepareEditTable(DataTable table)
    {
        GridCells.HookFormulas(table, list.Columns, name => MasterValueOf?.Invoke(name));   // 公式可以用編輯視窗上的欄位
        table.TableNewRow += (s, e) =>
        {
            foreach (var c in list.Columns.Where(c => !string.IsNullOrWhiteSpace(c.EditDefaultValue) && e.Row.Table.Columns.Contains(c.Column)))
            {
                try
                {
                    e.Row[c.Column] = DefaultValue.Resolve(c.EditDefaultValue, connectionString, name =>
                        e.Row.Table.Columns.Contains(name) && e.Row[name] != DBNull.Value ? e.Row[name] : MasterValueOf?.Invoke(name)) ?? DBNull.Value;
                }
                catch (Exception) { }                           // 型別對不上、SQL 錯誤就不帶
            }
        };
    }

    /// <summary>清單的資料有變動（重新載入、輸入、新增、刪除）</summary>
    public event Action<EditListView> Changed;

    /// <summary>清單上的資料有這個欄位（彙總函數找明細欄位用）</summary>
    public bool HasColumn(string column) => Grid.DataSource is DataTable t && t.Columns.Contains(column)
                                            || list.Columns.Any(c => c.Column.Equals(column, StringComparison.OrdinalIgnoreCase));

    /// <summary>彙總一欄明細（刪掉的列不算；清單沒有資料 = 沒有任何值）</summary>
    public decimal Aggregate(string function, string column)
    {
        var rows = Grid.DataSource is DataTable t && t.Columns.Contains(column)
            ? t.Rows.Cast<DataRow>().Where(r => r.RowState != DataRowState.Deleted).Select(r => r[column])
            : Enumerable.Empty<object>();
        return Formula.Aggregate(function, rows);
    }

    /// <summary>上層清單選取的那一列（第一個選取的）；沒有選取 = null</summary>
    private DataRow ParentRow() => parent?.SelectedRows().FirstOrDefault();

    private void ReloadChildren(bool force)
    {
        if (children.Count == 0) return;
        var row = SelectedRows().FirstOrDefault();
        if (!force && row == lastParentRow) return;
        lastParentRow = row;
        foreach (var child in children) child.Reload(null);
    }

    /// <summary>
    /// 重新載入：valueOf 回傳編輯視窗目前這筆的欄位值；關聯欄位的值是空的（例如新增中）就顯示空清單。
    /// 有上層清單時不用 valueOf，改取上層清單選取那一列的值（沒選取就是空清單）。下層清單跟著重新載入。
    /// 查詢失敗時顯示訊息，不影響編輯視窗其他功能
    /// </summary>
    public void Reload(Func<string, object> valueOf)
    {
        lastValueOf = valueOf;
        try
        {
            Load(valueOf);
        }
        finally
        {
            ReloadChildren(force: true);
        }
    }

    private void Load(Func<string, object> valueOf)
    {
        if (parent != null)
        {
            var row = ParentRow();
            var outer = valueOf;                                 // 上層清單那一列沒有的欄位（例如單號）取編輯視窗上的值
            valueOf = col => row != null && row.Table.Columns.Contains(col) ? row[col] : outer?.Invoke(col);
            if (row == null)
            {
                Grid.DataSource = null;                          // 上層清單還沒點選：沒有明細可列
                return;
            }
        }
        var links = list.Links;
        var table = new DataTable();
        try
        {
            if (list.IsSqlList)
            {
                // SQL 清單：@名稱 取編輯視窗（或上層清單）的值，沒有的當 NULL
                Grid.DataSource = SqlList.Load(connectionString, SqlList.Compose(connectionString, list.Sql, list.Columns, list.Joins), valueOf);
                if (editing && list.IsInlineEditSqlList) ApplySqlEditable();   // 輸入中重新載入：新的資料一樣可以改
                return;
            }
            var d = DbDialect.Of(connectionString);
            using var conn = d.Open(connectionString);
            using var cmd = d.CreateCommand(conn);
            var visible = list.Columns.Where(c => c.Visible).ToList();
            if (visible.Count == 0)
            {
                Grid.DataSource = null;
                return;
            }
            // 主鍵就算沒顯示也要查出來（列印選取的那筆時用主鍵讀資料）
            visible.AddRange(list.Columns.Where(c => c.IsKey && !c.IsJoin && !visible.Contains(c)));
            // 下層清單關聯要用的欄位（SQL 清單是 @參數）就算沒顯示也要查出來
            var childLinks = children.SelectMany(v => v.list.IsSqlList ? ButtonRunner.ParameterNames(v.list.Sql) : v.list.Links.Select(l => l.Master))
                                     .ToHashSet(StringComparer.OrdinalIgnoreCase);
            visible.AddRange(list.Columns.Where(c => childLinks.Contains(c.Column) && !visible.Contains(c)));
            if (TableEditable) visible.AddRange(list.Columns.Where(c => IsLinkColumn(c.Column) && !c.IsJoin && !visible.Contains(c)));   // 新增明細時要帶入關聯欄位
            // 本身資料表固定用別名 T0（有 JOIN 時，欄位名稱才不會跟關聯資料表衝突）
            string select = GridSql.Select(d, list.FullTableName(d), visible, list.Joins, links.Count == 0 ? MaxRowsWithoutLink : null);
            if (links.Count == 0)
            {
                cmd.CommandText = select + d.Limit(MaxRowsWithoutLink);
            }
            else
            {
                var conditions = new List<string>();
                for (int i = 0; i < links.Count; i++)
                {
                    object value = valueOf(links[i].Master);
                    if (value == null || value == DBNull.Value || (value is string s && s.Length == 0))
                    {
                        if (editing)
                        {
                            conditions.Add("1 = 0");             // 新增中：只要欄位，讓使用者可以輸入明細
                            continue;
                        }
                        Grid.DataSource = null;                  // 關聯欄位還沒有值：沒有明細可列
                        return;
                    }
                    d.AddParam(cmd, $"p{i}", value);
                    conditions.Add($"{GridSql.Base(d, links[i].Detail)} = {d.Param($"p{i}")}");
                }
                cmd.CommandText = $"{select} WHERE {string.Join(" AND ", conditions)}";
            }
            table = d.Fill(cmd);
            GridCells.FillEmptyFormulas(table, list.Columns, name => MasterValueOf?.Invoke(name));   // 公式欄位沒存值（例如只顯示在畫面的金額）：讀進來就算出來顯示
            if (TableEditable) PrepareEditTable(table);
            Grid.DataSource = table;
        }
        catch (Exception ex)
        {
            Grid.DataSource = null;
            MessageBox.Show($"讀取明細清單「{list.Title ?? list.TableName}」失敗：{ex.Message}", "提醒");
        }
    }

    /// <summary>清單上使用者選取的資料列（由上到下）</summary>
    public List<DataRow> SelectedRows() =>
        Grid.SelectedRows.Cast<DataGridViewRow>().Where(r => r.DataBoundItem is DataRowView).OrderBy(r => r.Index)
            .Select(r => ((DataRowView)r.DataBoundItem).Row).ToList();

    /// <summary>清單所在範圍（算視窗大小用）</summary>
    public static Size Extent(IEnumerable<EditListDefinition> lists)
    {
        int w = 0, h = 0;
        foreach (var l in lists)
        {
            w = Math.Max(w, l.X + Math.Max(l.Width, EditListBox.MinWidth) + 20);
            h = Math.Max(h, l.Y + Math.Max(l.Height, EditListBox.MinHeight) + 20);
        }
        return new Size(w, h);
    }
}
