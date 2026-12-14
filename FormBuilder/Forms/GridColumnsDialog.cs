using System.Data;

namespace FormBuilder;

/// <summary>
/// 單身 Grid 設定：上方設定單頭與單身的關聯欄位，下方勾選要顯示的欄位、改標題與寬度。
/// 按「確定」才寫回 GridDefinition
/// </summary>
public partial class GridColumnsDialog : Form
{
    private readonly GridDefinition grid;
    private readonly DataTable columnTable = new();
    private readonly DataTable linkTable = new();
    /// <summary>設定中的欄位與 JOIN（按「確定」才寫回 grid）；JOIN 帶進來的欄位也在 workColumns 裡</summary>
    private readonly List<GridColumnDefinition> workColumns;
    private readonly List<GridJoinDefinition> workJoins;
    private readonly HashSet<GridColumnDefinition> addedColumns = new();
    private readonly string connectionString;
    private string contextAlias;
    /// <summary>單頭清單：JOIN 加在單頭（畫面的 Joins）上，單頭主查詢一起查；null = 一般 Grid，JOIN 加在 Grid 自己身上</summary>
    private readonly List<GridJoinDefinition> masterJoins;
    /// <summary>單頭清單：畫面上的單頭欄位還在用的 JOIN（不能在這裡移除）</summary>
    private readonly HashSet<string> lockedAliases = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>單頭清單：單頭已經用掉的欄位名稱（JOIN 帶進來的欄位不能重複）</summary>
    private readonly List<string> usedNames = new();
    /// <summary>自訂按鈕欄位改過的按鈕動作（按「確定」才寫回欄位）</summary>
    private readonly Dictionary<GridColumnDefinition, ButtonDefinition> editedButtons = new();
    /// <summary>單頭（或編輯視窗）的欄位：開窗選取的傳入參數可以用</summary>
    private readonly List<string> masterColumnNames;
    /// <summary>「選項 / 格式」欄在開窗選取時顯示的開頭（只是顯示，不存）</summary>
    private const string PickerPrefix = "開窗：";

    /// <param name="connectionString">「JOIN 其他資料表」、「編輯視窗版面」設計器的「資料表」頁籤要用的連線字串</param>
    /// <param name="forEditList">true = 設定編輯視窗上的明細清單（沒有「編輯視窗版面」按鈕）</param>
    /// <param name="saveForm">編輯視窗版面設計器「檔案 → 儲存」要呼叫的存檔動作；null = 不能存檔</param>
    /// <param name="screenFont">畫面的字型（編輯視窗沒設定字型時跟它一樣）</param>
    /// <param name="masterList">單頭清單才要傳：畫面定義（JOIN 寫到畫面的單頭 JOIN）與單頭已經用掉的欄位名稱</param>
    public GridColumnsDialog(GridDefinition gridDefinition, List<string> masterColumns, string connectionString = null, bool forEditList = false,
                             Action saveForm = null, Font screenFont = null, (FormDefinition Form, IEnumerable<string> UsedNames)? masterList = null)
    {
        InitializeComponent();
        grid = gridDefinition;
        this.connectionString = connectionString;
        workColumns = grid.Columns.ToList();
        masterColumnNames = masterColumns.ToList();
        if (grid.IsMasterList && masterList is { } m)
        {
            masterJoins = m.Form.Joins;
            lockedAliases.UnionWith(m.Form.Fields.Where(f => f.IsJoin).Select(f => f.JoinAlias));
            usedNames.AddRange(m.UsedNames);
        }
        workJoins = (masterJoins ?? grid.Joins).Select(j => j.Clone()).ToList();
        Text = $"{(forEditList ? "明細清單欄位設定" : "單身欄位設定")}：{grid.TableSchema}.{grid.TableName}";
        btnLayout.Visible = !forEditList;

        // ---- 關聯欄位：單頭欄位 = 單身欄位 ----
        linkTable.Columns.Add("Master", typeof(string));
        linkTable.Columns.Add("Detail", typeof(string));
        foreach (var (master, detail) in grid.Links) linkTable.Rows.Add(master, detail);
        colMaster.Items.AddRange(masterColumns.Union(grid.Links.Select(l => l.Master)).Distinct().OrderBy(n => n).ToArray());
        colDetail.Items.AddRange(grid.Columns.Where(c => !c.IsJoin && !c.ScreenOnly).Select(c => c.Column).Union(grid.Links.Select(l => l.Detail)).Distinct().ToArray());
        dgvLinks.DataSource = linkTable;
        linkGroup.Visible = !grid.IsMasterList;            // 單頭清單就是單頭自己，不需要關聯欄位

        // ---- 欄位清單 ----
        columnTable.Columns.Add("Visible", typeof(bool));
        columnTable.Columns.Add("Column", typeof(string));
        columnTable.Columns.Add("Type", typeof(string));
        columnTable.Columns.Add("Header", typeof(string));
        columnTable.Columns.Add("Width", typeof(int));
        columnTable.Columns.Add("IsKey", typeof(bool));
        columnTable.Columns.Add("NoEntry", typeof(bool));
        columnTable.Columns.Add("Source", typeof(string));
        columnTable.Columns.Add("CellType", typeof(string));
        columnTable.Columns.Add("CellOptions", typeof(string));
        columnTable.Columns.Add("Formula", typeof(string));
        columnTable.Columns.Add("Decimals", typeof(string));
        columnTable.Columns.Add("Thousands", typeof(bool));
        columnTable.Columns.Add("AfterSelect", typeof(string));          // 執行後動作的 SQL 摘要（顯示用）
        columnTable.Columns.Add("AfterSql", typeof(string));
        columnTable.Columns.Add("AfterParams", typeof(string));
        columnTable.Columns.Add("AfterReturn", typeof(string));
        columnTable.Columns.Add("PickForm", typeof(string));             // 開窗選取（同編輯視窗的開窗設定）
        columnTable.Columns.Add("PickParams", typeof(string));
        columnTable.Columns.Add("PickReturn", typeof(string));
        columnTable.Columns.Add("PickMulti", typeof(bool));               // 開窗可以多選（其他筆各新增一列）
        columnTable.Columns.Add("Click", typeof(string));                // 點擊開啟的說明（顯示用，設定在 editedButtons / 欄位的 Button）
        columnTable.Columns.Add("HeaderGroup", typeof(string));          // 群組標題（兩層標題的上面一層）
        columnTable.Columns.Add("ForeColor", typeof(string));            // 這一欄資料的文字顏色（#RRGGBB）
        foreach (var c in workColumns) AddColumnRow(c);
        dgvColumns.Columns.Add(colClick);
        dgvColumns.Columns.Add(colHeaderGroup);
        colHeaderGroup.DisplayIndex = colHeader.DisplayIndex;            // 放在「標題」前面：上層、下層由左到右
        var colFore = GridCells.AddColorColumn(dgvColumns, "ForeColor", "文字顏色", "Grid 上這一欄資料的文字顏色：雙擊選顏色，按 Delete 清除（= 預設顏色）");
        colFore.DisplayIndex = colHeader.DisplayIndex + 1;               // 放在「標題」後面
        dgvColumns.DataSource = columnTable;
        dgvColumns.DataError += (s, e) => { MessageBox.Show("寬度請輸入數字。", "提醒"); e.Cancel = true; };

        // ---- JOIN 其他資料表：帶進來的欄位是唯讀的，只能改顯示、標題、寬度 ----
        btnJoin.Visible = !grid.IsMasterList || masterJoins != null;     // 單頭清單的 JOIN 加在單頭主查詢上
        btnJoin.Click += (s, e) => AddJoin();
        dgvColumns.CellBeginEdit += (s, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == colCellOptions.Index && IsPickerRow(e.RowIndex))
            {
                e.Cancel = true;
                return;
            }
            if (e.RowIndex < 0 || Convert.ToString(dgvColumns.Rows[e.RowIndex].Cells[colSource.Index].Value) == "") return;
            // 自訂文字框 / 數字框可以設公式、小數位數
            if (IsCustomText(ColumnAt(e.RowIndex)) && (e.ColumnIndex == colFormula.Index || e.ColumnIndex == colDecimals.Index)) return;
            if (e.ColumnIndex == colIsKey.Index || e.ColumnIndex == colNoEntry.Index || e.ColumnIndex == colFormula.Index || e.ColumnIndex == colDecimals.Index) e.Cancel = true;
            // 自訂欄位：類型建立時就決定了；「選項 / 格式」只有按鈕用來改按鈕文字
            if (ColumnAt(e.RowIndex) is { IsCustom: true } c &&
                (e.ColumnIndex == colCellType.Index || e.ColumnIndex == colCellOptions.Index && c.CellType is not (GridCellKind.按鈕 or GridCellKind.下拉選單 or GridCellKind.多欄下拉選單)))
                e.Cancel = true;
        };
        // 資料表的欄位選「按鈕」：格子畫成按鈕（顯示那一格的值），按下去執行這一欄的「點擊開啟」動作；還沒設定動作就接著設定
        dgvColumns.CellValueChanged += (s, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != colCellType.Index || ColumnAt(e.RowIndex) is not { IsCustom: false }) return;
            // 改成開窗選取：還沒設定開窗畫面就接著開設定；改成別的：「選項 / 格式」清掉開窗的說明
            int rowIndex = e.RowIndex;
            if (IsPickerRow(rowIndex))
            {
                BeginInvoke(() =>
                {
                    ShowPickerSummary(columnTable.Rows[rowIndex]);
                    if (Convert.ToString(columnTable.Rows[rowIndex]["PickForm"]) == "") EditPicker(rowIndex);
                });
                return;
            }
            if (Convert.ToString(columnTable.Rows[rowIndex]["CellOptions"]).StartsWith(PickerPrefix))
                BeginInvoke(() => columnTable.Rows[rowIndex]["CellOptions"] = DBNull.Value);
            if (Convert.ToString(dgvColumns.Rows[e.RowIndex].Cells[e.ColumnIndex].Value) != nameof(GridCellKind.按鈕)) return;
            var buttonColumn = ColumnAt(rowIndex);
            if (ClickButtonOf(buttonColumn) != null) return;
            BeginInvoke(() =>
            {
                EditClick(buttonColumn);
                if (ClickButtonOf(buttonColumn) == null)          // 沒設定按下去要做什麼：改回自動
                {
                    columnTable.Rows[rowIndex]["CellType"] = nameof(GridCellKind.自動);
                    MessageBox.Show("資料表的欄位設成「按鈕」要設定按下去做什麼（跟「點擊開啟」同一個設定），沒有設定就改回自動。", "提醒");
                }
            });
        };
        dgvColumns.CellMouseClick += (s, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            var c = ColumnAt(e.RowIndex);
            if (e.ColumnIndex == colClick.Index && c is { IsCustom: false })
            {
                dgvColumns.CurrentCell = dgvColumns[e.ColumnIndex, e.RowIndex];
                miClearClick.Enabled = ClickButtonOf(c) != null;
                ctxClick.Show(Cursor.Position);
                return;
            }
            if (c == null || !c.IsJoin && !c.IsCustom) return;
            dgvColumns.CurrentCell = dgvColumns[e.ColumnIndex, e.RowIndex];
            if (c.IsCustom)
            {
                miEditButton.Visible = c.CellType == GridCellKind.按鈕;
                miEditValueSql.Visible = IsCustomText(c);
                ctxCustom.Show(Cursor.Position);
                return;
            }
            contextAlias = c.JoinAlias;
            ctxJoin.Show(Cursor.Position);
        };
        miRemoveJoin.Click += (s, e) => RemoveJoin(contextAlias);

        // ---- 自訂欄位：勾選框、按鈕、日期選擇，不是資料表的欄位（不查詢、不存檔）----
        btnCustom.Click += (s, e) => AddCustom();
        miEditButton.Click += (s, e) => EditButton(CurrentColumn());
        miRemoveCustom.Click += (s, e) => RemoveCustom(CurrentColumn());
        miEditValueSql.Click += (s, e) => EditValueSql(CurrentColumn());
        ctxCustom.Items.AddRange(new ToolStripItem[] { miEditButton, miEditValueSql, miRemoveCustom });
        // ---- 點擊開啟：一般欄位點一下就用那一列的值開啟畫面（雙擊設定、右鍵清除）----
        miEditClick.Click += (s, e) => EditClick(CurrentColumn());
        miClearClick.Click += (s, e) => ClearClick(CurrentColumn());
        ctxClick.Items.AddRange(new ToolStripItem[] { miEditClick, miClearClick });
        dgvColumns.CurrentCellDirtyStateChanged += (s, e) =>
        {
            if (dgvColumns.IsCurrentCellDirty && dgvColumns.CurrentCell?.ColumnIndex == colCellType.Index)
                dgvColumns.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        // 「來源（JOIN）」點一下：看這個 JOIN 產生的 SQL、改關聯條件（會檢查兩邊型別）
        colSource.ToolTipText = "JOIN 帶進來的欄位：點一下看 JOIN 的 SQL、修改關聯條件";
        dgvColumns.CellClick += (s, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == colSource.Index && ColumnAt(e.RowIndex) is { IsJoin: true } jc) ShowJoinSql(jc.JoinAlias);
        };
        dgvColumns.CellDoubleClick += (s, e) =>
        {
            if (e.ColumnIndex >= 0 && dgvColumns.Columns[e.ColumnIndex].DataPropertyName == "ForeColor") return;   // 文字顏色欄雙擊是選顏色
            if (e.RowIndex >= 0 && e.ColumnIndex == colCellOptions.Index && IsPickerRow(e.RowIndex))
            {
                EditPicker(e.RowIndex);
                return;
            }
            if (e.RowIndex >= 0 && e.ColumnIndex == colFormula.Index)
            {
                EditFormula(e.RowIndex);
                return;
            }
            if (e.RowIndex >= 0 && e.ColumnIndex == colAfterSelect.Index)
            {
                EditAfterSelect(e.RowIndex);
                return;
            }
            if (e.RowIndex >= 0 && e.ColumnIndex == colClick.Index && ColumnAt(e.RowIndex) is { IsCustom: false } lc)
            {
                EditClick(lc);
                return;
            }
            if (e.RowIndex >= 0 && ColumnAt(e.RowIndex) is { IsCustom: true, CellType: GridCellKind.按鈕 } c && e.ColumnIndex != colHeader.Index && e.ColumnIndex != colCellOptions.Index)
                EditButton(c);
            else if (e.RowIndex >= 0 && ColumnAt(e.RowIndex) is { } t && IsCustomText(t) && e.ColumnIndex != colHeader.Index && e.ColumnIndex != colDecimals.Index)
                EditValueSql(t);
        };

        // ---- 調整欄位順序：決定 Grid 的欄位由左到右的順序（編輯視窗「重新排列成一欄」也照這個順序）----
        foreach (DataGridViewColumn col in dgvColumns.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;   // 點標題排序會跟移動打架
        btnUp.Click += (s, e) => MoveRow(-1);
        btnDown.Click += (s, e) => MoveRow(1);
        dgvColumns.KeyDown += (s, e) =>
        {
            if (e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down))
            {
                MoveRow(e.KeyCode == Keys.Up ? -1 : 1);
                e.Handled = true;
            }
        };

        // ---- 欄位篩選：欄位名稱、標題、群組標題、來源含有輸入的文字才列出來（只是隱藏其他列，順序、設定都不變）----
        var filterPanel = new Panel { Dock = DockStyle.Top, Height = 30 };
        var lblFilter = new Label { Text = "篩選欄位：", AutoSize = true, Location = new Point(2, 7) };
        txtFilter.Location = new Point(lblFilter.PreferredWidth + 4, 3);
        txtFilter.Width = 220;
        txtFilter.PlaceholderText = "欄位名稱或標題（Esc 清除）";
        chkOnlyShown.Location = new Point(txtFilter.Right + 12, 5);
        chkOnlyShown.AutoSize = true;
        filterPanel.Controls.AddRange(new Control[] { lblFilter, txtFilter, chkOnlyShown });
        columnGroup.Controls.Add(filterPanel);                          // 後加的先停靠：篩選列在上面，Grid 填滿其餘
        txtFilter.TextChanged += (s, e) => ApplyFilter();
        chkOnlyShown.CheckedChanged += (s, e) => ApplyFilter();
        txtFilter.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape && txtFilter.Text != "") { txtFilter.Clear(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down && FirstShownRow() >= 0) { dgvColumns.Focus(); e.Handled = true; }
        };
        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.Control && e.KeyCode == Keys.F) { txtFilter.Focus(); txtFilter.SelectAll(); e.Handled = e.SuppressKeyPress = true; }
        };
        // 新增 JOIN、自訂欄位、上移下移後重建的列也要套用篩選
        dgvColumns.RowsAdded += (s, e) => { if (Filtering) BeginInvoke(ApplyFilter); };
        dgvColumns.DataBindingComplete += (s, e) => { if (Filtering) BeginInvoke(ApplyFilter); };

        btnAll.Click += (s, e) => SetAllVisible(true);
        btnNone.Click += (s, e) => SetAllVisible(false);
        btnLayout.Click += (s, e) =>
        {
            // 版面設計器有自己的確定 / 取消，確定後版面就存在 Grid 上
            // 版面設計器也可以 JOIN 其他資料表：別名、欄位名稱不能跟這裡還沒存的 JOIN 重複
            dgvColumns.EndEdit();
            var before = grid.Columns.ToList();
            var layout = new EditLayoutDialog(grid, connectionString, saveForm, screenFont, masterJoins,
                                              workColumns.Select(c => c.Column).Concat(usedNames), workJoins.Select(j => j.Alias));
            // 不用 ShowDialog：版面設計器開著時還可以切到其他畫面對照；這個視窗先停用，版面設計器關掉才同步回來
            Enabled = false;
            layout.FormClosed += (s, e) =>
            {
                Enabled = true;
                if (!IsDisposed) SyncFromLayout(before);
            };
            layout.Show(this);
        };
        btnOk.Click += (s, e) => Apply();
        btnCancel.Click += (s, e) => { if (!Modal) Close(); };      // 非強制回應視窗設 DialogResult 不會自己關
    }

    /// <summary>版面設計器關掉後，把它在 Grid 上加的 JOIN、欄位，移除的 JOIN 欄位同步到這裡的清單</summary>
    private void SyncFromLayout(List<GridColumnDefinition> before)
    {
        // 版面設計器 JOIN 進來的（已經加到 Grid 上了）也加進這裡，按「確定」時才不會被蓋掉
        foreach (var j in (masterJoins ?? grid.Joins).Where(j => !workJoins.Any(x => x.Alias == j.Alias)))
            workJoins.Add(j.Clone());
        foreach (var c in grid.Columns.Where(c => !workColumns.Contains(c)).ToList())
        {
            workColumns.Add(c);
            AddColumnRow(c);
        }
        // 版面設計器移除的 JOIN 欄位（已經從 Grid 拿掉了）這裡也拿掉
        foreach (var c in before.Where(c => !grid.Columns.Contains(c)))
        {
            workColumns.Remove(c);
            columnTable.Rows.Cast<DataRow>().FirstOrDefault(r => (string)r["Column"] == c.Column)?.Delete();
        }
        columnTable.AcceptChanges();
        // 版面設計器也可以改「執行後動作」（同一個設定），以版面設計器存的為準
        foreach (DataRow row in columnTable.Rows)
        {
            if (workColumns.FirstOrDefault(x => x.Column == (string)row["Column"]) is not { } c) continue;
            row["AfterSql"] = (object)c.EditAfterSelectSql ?? DBNull.Value;
            row["AfterParams"] = (object)c.EditAfterSelectParams ?? DBNull.Value;
            row["AfterReturn"] = (object)c.EditAfterSelectReturn ?? DBNull.Value;
            row["AfterSelect"] = (object)AfterSelectSummary(c.EditAfterSelectSql) ?? DBNull.Value;
            row["PickForm"] = (object)c.EditPickerForm ?? DBNull.Value;
            row["PickParams"] = (object)c.EditPickerParams ?? DBNull.Value;
            row["PickReturn"] = (object)c.EditPickerReturn ?? DBNull.Value;
            row["PickMulti"] = c.EditPickerMulti;
            if (IsPickerKind(row)) ShowPickerSummary(row);
        }
    }

    private static bool IsPickerKind(DataRow row) => Convert.ToString(row["CellType"]) == nameof(GridCellKind.開窗選取);

    /// <summary>清單第 rowIndex 列的輸入方式是開窗選取</summary>
    private bool IsPickerRow(int rowIndex) =>
        rowIndex >= 0 && rowIndex < dgvColumns.Rows.Count && Convert.ToString(dgvColumns.Rows[rowIndex].Cells[colCellType.Index].Value) == nameof(GridCellKind.開窗選取);

    /// <summary>開窗選取的欄位：「選項 / 格式」顯示開哪個畫面（雙擊設定）</summary>
    private static void ShowPickerSummary(DataRow row)
    {
        string form = Convert.ToString(row["PickForm"]);
        row["CellOptions"] = form == "" ? PickerPrefix + "（雙擊設定）" : PickerPrefix + Path.GetFileName(form)
                             + (Convert.ToString(row["PickReturn"]) is { Length: > 0 } ret ? "，帶回 " + ret : "")
                             + (row["PickMulti"] is true ? "（可以多選）" : "");
    }

    /// <summary>開窗選取設定：開窗畫面、傳入參數、回傳對應（跟編輯視窗版面的開窗設定是同一個）</summary>
    private void EditPicker(int rowIndex)
    {
        var c = ColumnAt(rowIndex);
        if (c == null) return;
        dgvColumns.EndEdit();
        var row = columnTable.Rows[rowIndex];
        var rowColumns = workColumns.Where(x => !(x.IsCustom && x.CellType == GridCellKind.按鈕)).Select(x => x.Column);
        using var dlg = new GridPickerDialog(c.Column, c.Header ?? c.Column, Convert.ToString(row["PickForm"]), Convert.ToString(row["PickParams"]),
                                             Convert.ToString(row["PickReturn"]), row["PickMulti"] is true, rowColumns, masterColumnNames);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        static object Db(string v) => string.IsNullOrWhiteSpace(v) ? DBNull.Value : v.Trim();
        row["PickForm"] = Db(dlg.Settings.PickerForm);
        row["PickParams"] = Db(dlg.Settings.PickerParams);
        row["PickReturn"] = Db(dlg.Settings.PickerReturn);
        row["PickMulti"] = dlg.Settings.PickerMulti;
        ShowPickerSummary(row);
    }

    private readonly ContextMenuStrip ctxCustom = new();
    private readonly ToolStripMenuItem miEditButton = new("設定按鈕動作…");
    private readonly ToolStripMenuItem miRemoveCustom = new("移除這個自訂欄位");
    private readonly ToolStripMenuItem miEditValueSql = new("設定顯示資料的 SQL…");
    /// <summary>自訂文字框 / 數字框改過的顯示 SQL（按「確定」才寫回欄位）</summary>
    private readonly Dictionary<GridColumnDefinition, string> editedValueSql = new();

    /// <summary>自訂的文字框 / 數字框：只顯示資料，值由顯示 SQL 或公式帶出來</summary>
    private static bool IsCustomText(GridColumnDefinition c) => c is { IsCustom: true, CellType: GridCellKind.文字框 };

    /// <summary>自訂文字框 / 數字框：設定顯示資料的 SQL（@欄位 取同一列）</summary>
    private void EditValueSql(GridColumnDefinition c)
    {
        if (!IsCustomText(c)) return;
        dgvColumns.EndEdit();
        string sql = editedValueSql.TryGetValue(c, out var edited) ? edited : c.ValueSql;
        var rowColumns = workColumns.Where(x => x != c && !(x.IsCustom && x.CellType == GridCellKind.按鈕)).Select(x => x.Column);
        if (!CustomColumnDialog.EditValueSql(this, c.Header ?? c.Column, ref sql, rowColumns)) return;
        editedValueSql[c] = sql;
        var row = columnTable.Rows.Cast<DataRow>().FirstOrDefault(r => (string)r["Column"] == c.Column);
        if (row != null) row["Source"] = CustomSource(c, sql);
    }

    /// <summary>自訂欄位在「來源」欄顯示的說明</summary>
    private static string CustomSource(GridColumnDefinition c, string valueSql) =>
        IsCustomText(c) && !string.IsNullOrWhiteSpace(valueSql) ? "自訂欄位，SQL：" + AfterSelectSummary(valueSql) : "自訂欄位（不查詢、不存檔）";

    /// <summary>清單第 rowIndex 列對應的欄位</summary>
    private GridColumnDefinition ColumnAt(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= dgvColumns.Rows.Count) return null;
        string column = Convert.ToString(dgvColumns.Rows[rowIndex].Cells[colColumn.Index].Value);
        return workColumns.FirstOrDefault(x => x.Column == column);
    }

    private GridColumnDefinition CurrentColumn() => dgvColumns.CurrentCell == null ? null : ColumnAt(dgvColumns.CurrentCell.RowIndex);

    /// <summary>新增自訂欄位（勾選框、按鈕、日期選擇），加到清單最後面；按鈕接著設定動作</summary>
    private void AddCustom()
    {
        dgvColumns.EndEdit();
        using var dlg = new CustomColumnDialog(workColumns.Select(c => c.Column).Concat(usedNames));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var c = dlg.Column;
        workColumns.Add(c);
        AddColumnRow(c);
        dgvColumns.CurrentCell = dgvColumns[colHeader.Index, dgvColumns.Rows.Count - 1];
        if (c.CellType == GridCellKind.按鈕) EditButton(c);
    }

    private void EditButton(GridColumnDefinition c)
    {
        if (c is not { IsCustom: true, CellType: GridCellKind.按鈕 }) return;
        dgvColumns.EndEdit();
        var rowColumns = workColumns.Where(x => x.CellType != GridCellKind.按鈕 || !x.IsCustom).Select(x => x.Column);
        // 列印報表的樣板：用這個 Grid 的資料表、主鍵（照這裡目前勾的主鍵）設計，按下時印那一列
        bool DesignTemplate(ButtonDefinition button) =>
            PrintDesignerForm.OpenFor(button, this, FormDefinition.DefaultFolder, connectionString, grid.TableSchema, grid.TableName,
                                      columnTable.Rows.Cast<DataRow>().Where(r => r["IsKey"] is true).Select(r => (string)r["Column"])
                                          .Where(n => workColumns.Any(x => x.Column == n && !x.IsJoin && !x.IsCustom)).ToList());
        var edited = CustomColumnDialog.EditButton(this, editedButtons.TryGetValue(c, out var b) ? b : c.Button, c.Header ?? c.Column, rowColumns,
                                                   DesignTemplate);
        if (edited != null) editedButtons[c] = edited;
    }

    private readonly DataGridViewTextBoxColumn colClick = new()
    {
        DataPropertyName = "Click",
        HeaderText = "點擊開啟",
        ReadOnly = true,
        Width = 180,
        ToolTipText = "雙擊設定：執行時這一欄的文字變成藍色底線，點一下就用那一列的值開啟畫面（可以依條件開不同畫面）；右鍵清除",
    };
    private readonly DataGridViewTextBoxColumn colHeaderGroup = new()
    {
        DataPropertyName = "HeaderGroup",
        HeaderText = "群組標題",
        Width = 90,
        ToolTipText = "兩層標題的上面一層：相鄰的欄位填一樣的名稱（例如「設計」），執行時合併成一格橫跨這幾欄；空白 = 標題佔滿上下兩層",
    };
    private readonly ContextMenuStrip ctxClick = new();
    private readonly ToolStripMenuItem miEditClick = new("設定點擊開啟…");
    private readonly ToolStripMenuItem miClearClick = new("清除點擊開啟");

    /// <summary>一般欄位目前的點擊動作（改過還沒按「確定」的優先）</summary>
    private ButtonDefinition ClickButtonOf(GridColumnDefinition c) => editedButtons.TryGetValue(c, out var b) ? b : c.Button;

    private void SetClickText(GridColumnDefinition c)
    {
        var row = columnTable.Rows.Cast<DataRow>().FirstOrDefault(r => r.RowState != DataRowState.Deleted && (string)r["Column"] == c.Column);
        if (row != null) row["Click"] = (object)GridCells.LinkSummary(ClickButtonOf(c)) ?? DBNull.Value;
    }

    /// <summary>點擊開啟：跟按鈕動作同一個設定視窗，預設是開啟畫面（傳入參數用 @欄位 取那一列的值）</summary>
    private void EditClick(GridColumnDefinition c)
    {
        if (c is not { IsCustom: false }) return;
        dgvColumns.EndEdit();
        var rowColumns = workColumns.Where(x => !(x.IsCustom && x.CellType == GridCellKind.按鈕)).Select(x => x.Column);
        var edited = CustomColumnDialog.EditButton(this, ClickButtonOf(c) ?? new ButtonDefinition { Action = ButtonAction.開啟畫面 },
                                                   $"點擊「{c.Header ?? c.Column}」", rowColumns);
        if (edited == null) return;
        editedButtons[c] = edited;
        SetClickText(c);
    }

    private void ClearClick(GridColumnDefinition c)
    {
        if (c is not { IsCustom: false }) return;
        editedButtons[c] = null;
        SetClickText(c);
    }

    /// <summary>公式編輯視窗：左邊列出同一列的其他欄位（按鈕欄位除外）</summary>
    private void EditFormula(int rowIndex)
    {
        var c = ColumnAt(rowIndex);
        if (c == null || c.IsJoin || c.IsCustom && !IsCustomText(c)) return;     // JOIN、自訂欄位（文字框 / 數字框除外）不能設公式
        dgvColumns.EndEdit();
        var fields = columnTable.Rows.Cast<DataRow>()
            .Where(r => (string)r["Column"] != c.Column)
            .Select(r => workColumns.First(x => x.Column == (string)r["Column"]))
            .Where(x => !(x.IsCustom && x.CellType == GridCellKind.按鈕))
            .Select(x => (x.Column, x.Header ?? x.Column));
        using var dlg = new FormulaDialog(Convert.ToString(columnTable.Rows[rowIndex]["Formula"]), fields, "同一列的欄位，和畫面上的欄位（雙擊插入）",
                                          masterColumnNames.Select(n => (n, n)));
        if (dlg.ShowDialog(this) == DialogResult.OK) columnTable.Rows[rowIndex]["Formula"] = dlg.Formula == "" ? DBNull.Value : dlg.Formula;
    }

    /// <summary>執行後動作：這一格的值改了就執行 SQL，查出來的值帶進同一列（跟編輯視窗版面的「執行後動作」是同一個設定）</summary>
    private void EditAfterSelect(int rowIndex)
    {
        var c = ColumnAt(rowIndex);
        if (c == null || c.IsJoin || c.IsCustom || c.NoEntry) return;      // 不能輸入的欄位不會改值
        dgvColumns.EndEdit();
        var row = columnTable.Rows[rowIndex];
        var rowColumns = workColumns.Where(x => !(x.IsCustom && x.CellType == GridCellKind.按鈕)).Select(x => x.Column);
        using var dlg = new AfterSelectDialog(c.Header ?? c.Column, Convert.ToString(row["AfterSql"]), Convert.ToString(row["AfterParams"]),
                                              Convert.ToString(row["AfterReturn"]), rowColumns);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        row["AfterSql"] = (object)dlg.Sql ?? DBNull.Value;
        row["AfterParams"] = (object)dlg.Params ?? DBNull.Value;
        row["AfterReturn"] = (object)dlg.Return ?? DBNull.Value;
        row["AfterSelect"] = (object)AfterSelectSummary(dlg.Sql) ?? DBNull.Value;
    }

    private static string AfterSelectSummary(string sql) =>
        string.IsNullOrWhiteSpace(sql) ? null : string.Join(" ", sql.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

    private void RemoveCustom(GridColumnDefinition c)
    {
        if (c is not { IsCustom: true }) return;
        if (MessageBox.Show($"確定要移除自訂欄位「{c.Header ?? c.Column}」嗎？", "提醒", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        dgvColumns.EndEdit();
        workColumns.Remove(c);
        editedButtons.Remove(c);
        editedValueSql.Remove(c);
        columnTable.Rows.Cast<DataRow>().FirstOrDefault(r => (string)r["Column"] == c.Column)?.Delete();
        columnTable.AcceptChanges();
    }

    private void AddColumnRow(GridColumnDefinition c)
    {
        string type = c.IsCustom ? "（自訂）" : c.MaxLength > 0 ? $"{c.DataType}({c.MaxLength})" : c.MaxLength == -1 ? $"{c.DataType}(max)" : c.DataType;
        string source = c.IsCustom ? CustomSource(c, c.ValueSql) : "";
        if (c.IsJoin)
        {
            var join = workJoins.FirstOrDefault(j => j.Alias == c.JoinAlias);
            source = join == null ? $"單頭 JOIN {c.JoinAlias}：{c.SourceColumn}" : $"{c.JoinAlias}：{join.TableName}.{c.SourceColumn}";   // 單頭清單上的是單頭 JOIN 的欄位
        }
        columnTable.Rows.Add(c.Visible, c.Column, type, c.Header, c.Width, c.IsKey, c.NoEntry, source, c.CellType.ToString(), c.CellOptions,
                             c.Formula, c.Decimals >= 0 ? c.Decimals.ToString() : null, c.ShowsThousands,
                             AfterSelectSummary(c.EditAfterSelectSql), c.EditAfterSelectSql, c.EditAfterSelectParams, c.EditAfterSelectReturn,
                             c.EditPickerForm, c.EditPickerParams, c.EditPickerReturn, c.EditPickerMulti);
        var added = columnTable.Rows[columnTable.Rows.Count - 1];
        if (IsPickerKind(added)) ShowPickerSummary(added);
        if (!c.IsCustom) added["Click"] = (object)GridCells.LinkSummary(ClickButtonOf(c)) ?? DBNull.Value;
        added["HeaderGroup"] = (object)c.HeaderGroup ?? DBNull.Value;
        added["ForeColor"] = (object)c.ForeColorHtml ?? DBNull.Value;
    }

    /// <summary>JOIN 其他資料表：選資料表、關聯條件、要帶進來的欄位，帶進來的欄位加到清單最後面</summary>
    private void AddJoin()
    {
        dgvColumns.EndEdit();
        int n = 1;
        while (workJoins.Any(j => j.Alias == $"J{n}")) n++;
        var localColumns = workColumns.Where(c => !c.IsJoin && !c.ScreenOnly)
            .Select(c => new ColumnInfo { Name = c.Column, DataType = c.DataType, IsPrimaryKey = c.IsKey }).ToList();
        using var dlg = new JoinDialog(connectionString, $"J{n}", localColumns, workColumns.Select(c => c.Column).Concat(usedNames));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        workJoins.Add(dlg.Join);
        foreach (var c in dlg.NewColumns)
        {
            workColumns.Add(c);
            addedColumns.Add(c);
            AddColumnRow(c);
        }
    }

    /// <summary>顯示 JOIN 的 SQL，可以改關聯條件或移除這個 JOIN（單頭 JOIN 不在這裡改）</summary>
    private void ShowJoinSql(string alias)
    {
        var join = workJoins.FirstOrDefault(j => j.Alias == alias);
        if (join == null)
        {
            MessageBox.Show($"這是單頭 JOIN {alias} 的欄位，要在畫面設計的單頭欄位修改關聯條件。", "JOIN");
            return;
        }
        dgvColumns.EndEdit();
        var local = workColumns.Where(c => !c.IsJoin && !c.ScreenOnly).Select(c => (c.Column, c.DataType));
        var picked = workColumns.Where(c => c.JoinAlias == alias).Select(c => $"{alias}.[{c.SourceColumn ?? c.Column}] AS [{c.Column}]");
        using var dlg = new JoinSqlDialog(join, grid.TableSchema, grid.TableName, local, picked, connectionString, !lockedAliases.Contains(alias));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (dlg.RemoveRequested) RemoveJoin(alias);
        else
        {
            join.LinkText = dlg.LinkText;
            join.SourceSql = dlg.SourceSql;                    // 自訂來源（子查詢）、自訂 ON 條件
            join.OnSql = dlg.OnSql;
        }
    }

    /// <summary>移除一個 JOIN，連同它帶進來的欄位</summary>
    private void RemoveJoin(string alias)
    {
        if (alias == null) return;
        if (lockedAliases.Contains(alias))
        {
            MessageBox.Show($"畫面上的單頭欄位還在用 JOIN {alias}，不能在這裡移除。不要顯示的話，取消勾選「顯示」就好。", "提醒");
            return;
        }
        var columns = workColumns.Where(c => c.JoinAlias == alias).ToList();
        if (MessageBox.Show($"確定要移除 JOIN {alias}（{columns.Count} 個欄位）嗎？", "提醒", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        dgvColumns.EndEdit();
        foreach (var c in columns)
        {
            workColumns.Remove(c);
            addedColumns.Remove(c);
            var row = columnTable.Rows.Cast<DataRow>().FirstOrDefault(r => (string)r["Column"] == c.Column);
            row?.Delete();
        }
        columnTable.AcceptChanges();
        workJoins.RemoveAll(j => j.Alias == alias);
    }

    /// <summary>目前選的欄位上移 / 下移一列（delta = -1 / 1），移完維持選取在同一個欄位</summary>
    private readonly TextBox txtFilter = new();
    private readonly CheckBox chkOnlyShown = new() { Text = "只列出勾選顯示的欄位" };
    private bool applyingFilter;

    private bool Filtering => txtFilter.Text.Trim() != "" || chkOnlyShown.Checked;

    private int FirstShownRow() =>
        dgvColumns.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Visible)?.Index ?? -1;

    /// <summary>
    /// 依篩選文字隱藏不符合的列（不是 DataView 篩選：列的索引要跟 columnTable 一致，其他功能都靠索引找資料列）。
    /// 比對欄位名稱、標題、群組標題、來源（JOIN 的資料表），不分大小寫
    /// </summary>
    private void ApplyFilter()
    {
        if (applyingFilter || IsDisposed) return;
        applyingFilter = true;
        try
        {
            dgvColumns.EndEdit();
            string text = txtFilter.Text.Trim();
            bool onlyShown = chkOnlyShown.Checked;
            var current = dgvColumns.CurrentCell;
            int rowIndex = current?.RowIndex ?? -1;
            int columnIndex = current != null && current.OwningColumn.Visible ? current.ColumnIndex : colHeader.Index;
            dgvColumns.CurrentCell = null;                              // 目前所在的列不能隱藏
            foreach (DataGridViewRow r in dgvColumns.Rows)
            {
                if (r.DataBoundItem is not DataRowView v) continue;
                bool match = (!onlyShown || v["Visible"] is true)
                             && (text == "" || new[] { "Column", "Header", "HeaderGroup", "Source" }
                                     .Any(name => Convert.ToString(v[name]).Contains(text, StringComparison.OrdinalIgnoreCase)));
                if (r.Visible != match) r.Visible = match;
            }
            int target = rowIndex >= 0 && rowIndex < dgvColumns.Rows.Count && dgvColumns.Rows[rowIndex].Visible ? rowIndex : FirstShownRow();
            if (target >= 0) dgvColumns.CurrentCell = dgvColumns[columnIndex, target];
            int shown = dgvColumns.Rows.Cast<DataGridViewRow>().Count(r => r.Visible);
            columnGroup.Text = "Grid 欄位（勾選要顯示的欄位；主鍵用來修改、刪除明細）"
                               + (Filtering ? $"　篩選出 {shown} / {dgvColumns.Rows.Count} 個欄位" : "");
        }
        finally
        {
            applyingFilter = false;
        }
    }

    private void MoveRow(int delta)
    {
        dgvColumns.EndEdit();
        if (dgvColumns.CurrentCell == null) return;
        int index = dgvColumns.CurrentCell.RowIndex;
        int target = index + delta;
        // 篩選中：跳過隱藏的列，移到上一個 / 下一個看得到的欄位的位置
        while (target >= 0 && target < dgvColumns.Rows.Count && !dgvColumns.Rows[target].Visible) target += delta;
        if (target < 0 || target >= columnTable.Rows.Count) return;
        int columnIndex = dgvColumns.CurrentCell.ColumnIndex;
        var values = columnTable.Rows[index].ItemArray;
        columnTable.Rows.RemoveAt(index);
        var moved = columnTable.NewRow();
        moved.ItemArray = values;
        columnTable.Rows.InsertAt(moved, target);
        dgvColumns.CurrentCell = dgvColumns[columnIndex, target];
    }

    private void SetAllVisible(bool visible)
    {
        dgvColumns.EndEdit();
        // 篩選中只改篩選出來的欄位
        foreach (DataGridViewRow r in dgvColumns.Rows)
            if (r.Visible && r.DataBoundItem is DataRowView v) v["Visible"] = visible;
    }

    private void Apply()
    {
        dgvColumns.EndEdit();
        dgvLinks.EndEdit();
        var links = linkTable.Rows.Cast<DataRow>()
            .Where(r => r.RowState != DataRowState.Deleted)
            .Select(r => (Master: Convert.ToString(r["Master"]).Trim(), Detail: Convert.ToString(r["Detail"]).Trim()))
            .Where(l => l.Master != "" && l.Detail != "")
            .ToList();
        if (links.Count == 0 && !grid.IsMasterList &&
            MessageBox.Show("沒有設定關聯欄位，單身會列出整張資料表的資料。確定要這樣設定嗎？", "提醒", MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        if (!columnTable.Rows.Cast<DataRow>().Any(r => (bool)r["Visible"]))
        {
            MessageBox.Show("至少要顯示一個欄位。", "提醒");
            return;
        }

        grid.LinkText = string.Join(", ", links.Select(l => $"{l.Master}={l.Detail}"));
        foreach (DataRow row in columnTable.Rows)
        {
            var c = workColumns.First(x => x.Column == (string)row["Column"]);
            c.Visible = (bool)row["Visible"];
            c.Header = string.IsNullOrWhiteSpace(Convert.ToString(row["Header"])) ? c.Column : (string)row["Header"];
            c.HeaderGroup = Convert.ToString(row["HeaderGroup"]).Trim() is { Length: > 0 } hg ? hg : null;
            c.ForeColorHtml = Convert.ToString(row["ForeColor"]) is { Length: > 0 } fc ? fc : null;
            c.Width = Math.Clamp(row["Width"] is int w ? w : 100, 30, 800);
            // JOIN 帶進來的欄位一律只顯示、不是主鍵（不能寫回關聯資料表）
            // 自訂欄位一律不存檔、類型不變
            c.IsKey = !c.IsJoin && !c.IsCustom && (bool)row["IsKey"];
            c.NoEntry = c.IsJoin || c.IsCustom || (bool)row["NoEntry"];
            if (editedButtons.TryGetValue(c, out var button)) c.Button = button;
            // 資料表欄位的「按鈕」要有點擊動作（c.Button）才算數，沒有就是自動
            if (!c.IsCustom)
                c.CellType = Enum.TryParse<GridCellKind>(Convert.ToString(row["CellType"]), out var kind) && (kind != GridCellKind.按鈕 || c.Button != null) ? kind : GridCellKind.自動;
            c.CellOptions = string.IsNullOrWhiteSpace(Convert.ToString(row["CellOptions"])) || c.CellType == GridCellKind.開窗選取
                            || Convert.ToString(row["CellOptions"]).StartsWith(PickerPrefix) ? null : Convert.ToString(row["CellOptions"]).Trim();
            c.EditPickerForm = Convert.ToString(row["PickForm"]) is { Length: > 0 } pf ? pf : null;
            c.EditPickerParams = Convert.ToString(row["PickParams"]) is { Length: > 0 } pp ? pp : null;
            c.EditPickerReturn = Convert.ToString(row["PickReturn"]) is { Length: > 0 } pr ? pr : null;
            c.EditPickerMulti = row["PickMulti"] is true && c.EditPickerForm != null;
            if (editedValueSql.TryGetValue(c, out var valueSql)) c.ValueSql = valueSql;
            c.Formula = c.IsJoin || c.IsCustom && !IsCustomText(c) || string.IsNullOrWhiteSpace(Convert.ToString(row["Formula"])) ? null : Convert.ToString(row["Formula"]).Trim();
            c.EditAfterSelectSql = Convert.ToString(row["AfterSql"]) is { Length: > 0 } sql ? sql : null;
            c.EditAfterSelectParams = Convert.ToString(row["AfterParams"]) is { Length: > 0 } ps ? ps : null;
            c.EditAfterSelectReturn = Convert.ToString(row["AfterReturn"]) is { Length: > 0 } ret ? ret : null;
            c.Decimals = int.TryParse(Convert.ToString(row["Decimals"]), out int decimals) && decimals >= 0 ? Math.Min(decimals, 10) : -1;
            // 千分位：跟自動判斷一樣就存 null（之後改型別還是跟著自動）
            bool thousands = row["Thousands"] is true;
            c.Thousands = thousands == TypeHelper.UsesThousands(c.DataType, c.IsKey) ? null : thousands;
            if (c.IsCustom && c.Button != null) c.Button.Text = GridCells.ButtonText(c);     // 確認訊息、錯誤提醒的標題用按鈕文字
            if (c.IsLink) c.Button.Text = c.Header;                                          // 點擊開啟：提醒的標題用欄位標題
        }
        // 已經設計過編輯視窗版面時，新帶進來的欄位預設不放進編輯視窗（不然會全部疊在左上角），要用的話到版面設計器拖進去
        if (grid.HasEditLayout)
            foreach (var c in addedColumns) c.EditVisible = false;
        // 就地更新（編輯視窗明細清單的欄位清單跟這個是同一個 List）
        // 欄位順序照清單目前的順序（上移 / 下移調整的結果）
        var ordered = columnTable.Rows.Cast<DataRow>().Select(r => workColumns.First(x => x.Column == (string)r["Column"])).ToList();
        grid.Columns.Clear();
        grid.Columns.AddRange(ordered);
        if (masterJoins != null)
        {
            masterJoins.Clear();                           // 單頭清單：寫回畫面的單頭 JOIN（同一個 List，單頭欄位也在用）
            masterJoins.AddRange(workJoins);
        }
        else grid.Joins = workJoins;
        DialogResult = DialogResult.OK;
        if (!Modal) Close();
    }
}
