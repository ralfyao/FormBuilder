using System.Data;
using System.Data.Common;

namespace FormBuilder;

/// <summary>
/// 使用者操作的畫面（類似 4GL 的 i 類單檔維護程式）：
/// 查詢 → 輸入條件 → 確定，查到的資料用首筆 / 上筆 / 下筆 / 末筆切換；
/// 新增、修改時輸入完按確定寫回資料表，按取消放棄。
/// 有單身 Grid 時（類似 4GL t 類程式）：Grid 只列出目前單頭的明細，按「單身」後可在 Grid 新增、修改、刪除明細
/// </summary>
public partial class RuntimeForm : Form, IRecordNavigator
{
    /// <summary>畫面目前的狀態：瀏覽（不可輸入）、輸入查詢條件、新增、修改</summary>
    private enum Mode { Browse, Query, Insert, Modify, Detail }

    private readonly FormDefinition def;
    private readonly Dictionary<FieldDefinition, Control> inputs = new();
    /// <summary>輸入框的游標順序（畫面位置由上而下、由左而右）</summary>
    private List<Control> focusOrder = new();
    private Mode mode = Mode.Browse;
    /// <summary>查詢結果；current 是目前顯示第幾筆（0 起算，-1 = 沒有資料）</summary>
    private DataTable results = new();
    private int current = -1;

    /// <summary>一個單身：Grid 與它目前的明細資料</summary>
    private sealed class DetailPart
    {
        public GridDefinition Def { get; init; }
        public DataGridView Grid { get; init; }
        public DataTable Table { get; set; } = new();
        /// <summary>單身設了「逐筆顯示」：蓋在 Grid 上一次顯示一筆；null = 照常列成表格</summary>
        public DetailRecordView View { get; set; }
    }

    // 單身：可以有好幾個（各自的資料表與關聯欄位），按「單身」時全部一起輸入、一起存檔
    private readonly List<DetailPart> details = new();
    private bool HasDetail => details.Count > 0;

    // 單頭清單：列出查詢結果，點選一列切換單頭
    private readonly GridDefinition listDef;
    private readonly DataGridView listGrid;
    private bool syncingList;                  // 程式在同步選取列時，不要觸發「切換單頭」

    // SQL 清單：資料來自後台寫的 SELECT（唯讀），切換單頭時用 @單頭欄位 重查
    private readonly List<(GridDefinition Def, DataGridView Grid)> sqlGrids = new();
    /// <summary>後台設計的按鈕，以及對應的控制項</summary>
    private readonly List<(ButtonDefinition Def, Button Control)> customButtons = new();
    /// <summary>查詢模式是由哪個「自訂查詢」按鈕開始的；null = 內建查詢</summary>
    private ButtonDefinition customQuery;

    /// <summary>選取視窗模式（別的畫面的「開啟畫面」按鈕設了回傳對應）：雙擊清單或按「選取帶回」就關閉</summary>
    private readonly bool pickMode;
    /// <summary>開啟時帶進來的參數（「傳入參數」）；同名的欄位當查詢條件，執行SQL 的 @名稱 也查得到</summary>
    private readonly Dictionary<string, object> openParams;
    /// <summary>選取視窗模式下使用者選的那筆</summary>
    public DataRow PickedRow { get; private set; }
    /// <summary>選取視窗可以多選（別的畫面的按鈕設了「帶回到 Grid」）：清單上選的每一筆都帶回</summary>
    public bool MultiPick { get; init; }
    /// <summary>選取視窗模式下使用者選的所有資料（沒有多選時只有 PickedRow 一筆）</summary>
    public IReadOnlyList<DataRow> PickedRows { get; private set; } = Array.Empty<DataRow>();
    /// <summary>查詢條件畫面模式（別的畫面的「開啟查詢條件畫面」按鈕）：輸入條件按「查詢」就關閉，把條件帶回去，不在這裡查</summary>
    private readonly bool conditionMode;
    /// <summary>查詢條件畫面上的「全部符合 / 任一符合」</summary>
    private ToolStripComboBox cboMatch;
    /// <summary>查詢條件畫面模式下使用者按「查詢」帶回的條件</summary>
    public ConditionResult ConditionResult { get; private set; }
    /// <summary>新增、修改、刪除成功後自動關閉（別的畫面的「開啟畫面」按鈕設了「存檔後關閉並重新整理」）</summary>
    public bool CloseAfterSave { get; set; }
    /// <summary>打開後直接新增（不先用傳入參數查詢）；傳入參數照樣帶進欄位（別的畫面的「開啟畫面」按鈕設了「開啟後直接新增」）</summary>
    public bool StartInsert { get; set; }
    /// <summary>
    /// 只開編輯視窗（別的畫面清單的「雙擊開啟畫面」設了「直接開編輯視窗」）：這個畫面本身不顯示，
    /// 用傳入參數查到第一筆就開它的編輯視窗，編輯視窗關了這個畫面也關
    /// </summary>
    public bool EditWindowOnly { get; set; }
    /// <summary>這個視窗開著的期間有沒有存檔成功過（開啟它的畫面據此重新整理）</summary>
    public bool Saved { get; private set; }
    /// <summary>最後存檔那筆的主鍵（刪除時是 null）</summary>
    public Dictionary<string, object> SavedKey { get; private set; }
    /// <summary>上一次查詢的 SQL 與參數：別的畫面存檔後，用同樣的條件重新查詢</summary>
    private (string Sql, List<(string Name, object Value)> Params, bool Partial)? lastQuery;
    /// <summary>
    /// 清單查詢時沒有讀的欄位還沒補讀的列：單頭清單裡沒勾顯示的 JOIN 欄位（只給編輯視窗用）清單查詢時不 JOIN，
    /// 開編輯視窗、切到那一筆時才用主鍵把整筆讀回來
    /// </summary>
    private HashSet<DataRow> partialRows;
    /// <summary>目前使用者對這個畫面的權限（沒登入 = 全開）</summary>
    private FormPermission perm = FormPermission.All;
    /// <summary>
    /// 角色的編修權限（不管工具列有沒有顯示新增、修改、刪除）：自訂的「執行SQL」按鈕、按鈕的執行後動作看這個。
    /// 工具列不顯示修改只是不讓使用者直接改單頭，畫面上設計好的按鈕照樣可以用
    /// </summary>
    private bool canRunSql = true;

    public RuntimeForm(FormDefinition definition) : this(definition, null, false) { }

    /// <summary>開成查詢條件畫面；matchAny = 預設「任一符合」（OR）</summary>
    public static RuntimeForm ForConditions(FormDefinition definition, bool matchAny) =>
        new(definition, null, pickMode: false, conditionMode: true, matchAny: matchAny);

    public RuntimeForm(FormDefinition definition, IDictionary<string, object> parameters, bool pickMode,
                       bool conditionMode = false, bool matchAny = false)
    {
        InitializeComponent();
        this.pickMode = pickMode;
        this.conditionMode = conditionMode;
        openParams = parameters == null ? new(StringComparer.OrdinalIgnoreCase) : new(parameters, StringComparer.OrdinalIgnoreCase);
        def = definition;
        perm = SysContext.PermissionFor(def.FormKey);                        // 登入時依角色權限；沒登入、系統管理者 = 全開
        // 「編修」權限 = 新增、修改、刪除（主畫面、編輯視窗的按鈕都看這裡；舊資料的新增、刪除勾選不再使用）
        perm = perm with { Insert = perm.Modify, Delete = perm.Modify };
        canRunSql = perm.Modify;
        // 畫面設定不顯示新增、修改、刪除、輸出按鈕：編輯視窗、清單右鍵選單也不能做（只要查詢的畫面）
        perm = perm with
        {
            Insert = perm.Insert && def.Toolbar.HasFlag(ToolbarButtons.新增),
            Modify = perm.Modify && def.Toolbar.HasFlag(ToolbarButtons.修改),
            Delete = perm.Delete && def.Toolbar.HasFlag(ToolbarButtons.刪除),
            Export = perm.Export && def.Toolbar.HasFlag(ToolbarButtons.輸出),
        };
        Text = def.Title;

        // 工具列按鈕在 Designer.cs
        btnQuery.Click += (s, e) => BeginQuery();
        btnInsert.Click += (s, e) => BeginInsert();
        btnModify.Click += (s, e) => BeginModify();
        btnDelete.Click += (s, e) => DeleteRecord();
        btnDetail.Click += (s, e) => BeginDetail();
        btnFirst.Click += (s, e) => MoveTo(0);
        btnPrevious.Click += (s, e) => MoveTo(current - 1);
        btnNext.Click += (s, e) => MoveTo(current + 1);
        btnLast.Click += (s, e) => MoveTo(results.Rows.Count - 1);
        btnOk.Click += (s, e) => Accept();
        btnCancel.Click += (s, e) => CancelEdit();
        btnExit.Click += (s, e) => Close();

        // 欄位、按鈕、Grid 依畫面定義動態產生到 body（body 在 Designer.cs）
        body.BackColor = ColorText.BackOrDefault(def.BackColor);             // 後台設定的畫面底色
        body.Font = def.ScreenFont(body.Font);                               // 後台設定的畫面字型、大小（欄位、Grid、按鈕都跟著）
        Color labelColor = ColorText.LabelColor(def.BackColor);              // 底色深時標籤用白字
        foreach (var f in def.Fields)
        {
            if (!f.IsTextLabel)                              // 文字標籤本身就是文字，不另外放標籤
            body.Controls.Add(new Label
            {
                Text = f.Label,
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true,
                ForeColor = f.LabelColorOr(labelColor),       // 標籤字體顏色
                Font = LabelGeometry.Font(f, body.Font),                                              // 標籤字體大小
                Bounds = new Rectangle(f.X, f.Y, f.LabelWidth, LabelGeometry.Height(LabelGeometry.Font(f, body.Font), f.Height)),   // 字放大時標籤跟著變高
            });
            Control input = CreateInput(f);
            if (input is RadioGroup) input.ForeColor = labelColor;
            if (f.IsTextLabel) input.ForeColor = f.LabelColorOr(labelColor);
            InputHelper.ApplyLook(f, input, body.Font);      // 字體大小、底色
            RoundedStyle.Place(body, input, new Rectangle(f.X + (f.IsTextLabel ? 0 : f.LabelWidth) + 4, f.Y, Math.Max(f.Width, 30), Math.Max(f.Height, FieldDefinition.DefaultHeight)));   // 圓角外觀
            inputs[f] = input;
        }
        HookVariables();
        focusOrder = InputHelper.ApplyFocusOrder(inputs);    // Tab / Enter 照畫面位置由左而右、由上而下
        // 欄位的開窗選取：瀏覽時不開（跟選取視窗按鈕一樣，輸入中、查詢中才能用）
        ButtonRunner.AttachPickers(inputs, b => { if (mode != Mode.Browse) OpenOtherForm(b); });
        // 下拉選單的執行後動作：@名稱 先找畫面上的欄位，再找目前這筆、開啟時的傳入參數；查出來的值填回畫面上的欄位
        ButtonRunner.AttachAfterSelect(inputs, def.ConnectionString, name =>
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            return openParams.TryGetValue(name, out var param) ? param : null;
        }, def.FormKey);
        // 選項 SQL 用到 @畫面欄位的下拉選單（連動下拉）：欄位改了就重查選項
        InputHelper.AttachDependentItems(inputs, def.ConnectionString, name =>
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            return openParams.TryGetValue(name, out var param) ? param : null;
        });
        HookJoinRefresh();
        HookFormulas();

        // 後台從工具箱拖進來的按鈕
        foreach (var b in def.Buttons)
        {
            var button = ButtonRunner.CreateControl(b);
            button.Click += (s, e) => RunButton(b);
            customButtons.Add((b, button));
            body.Controls.Add(button);
            ButtonRunner.ApplyFont(b, button);              // 按鈕自己設的字型、大小
        }

        foreach (var g in def.Grids.Where(g => !g.IsMasterList && !g.IsSqlList))
        {
            var part = new DetailPart { Def = g, Grid = CreateDetailGrid(g, def.ConnectionString) };
            HookEditDialog(part.Grid, index => EditDetailRow(part, index));
            GridCells.HookCustomColumns(part.Grid, (c, row) => RunRowButton(c, row, () => LoadDetail(part)), def.ConnectionString);
            // 單身欄位的執行後動作：@名稱 先找同一列，再找單頭畫面上的欄位、目前這筆；查出來的值帶進同一列
            GridCells.HookAfterSelect(part.Grid, def.ConnectionString, MasterValueOf);
            // 輸入方式 = 開窗選取：「…」或 F4 開選取視窗，選的值帶回同一列
            GridCells.HookPickers(part.Grid, MasterValueOf, def.SourcePath, this, def.ConnectionString);
            // 逐筆顯示：用單身的編輯視窗版面一次顯示一筆（放進 Grid 的外框，見下面停靠的地方），「修改」直接在原畫面改這一筆
            if (g.RecordView)
            {
                var recordPart = part;
                part.View = new DetailRecordView(g, part.Grid, def.ConnectionString, body.Font,
                                                 c => c.NoEntry || c.IsIdentity || c.IsKey || IsLinkColumn(recordPart, c.Column),
                                                 (row, values) => UpdateDetailRow(recordPart, row, values, inPlace: true),
                                                 RecordViewEditing,
                                                 canEdit: perm.Modify && g.KeyColumns.Count > 0, sourcePath: def.SourcePath);
            }
            details.Add(part);
        }
        btnDetail.Visible = HasDetail;
        foreach (var g in def.Grids.Where(g => g.IsSqlList))
        {
            var sqlGrid = CreateDetailGrid(g, def.ConnectionString);         // 唯讀
            sqlGrids.Add((g, sqlGrid));
            HookSqlListOpen(g, sqlGrid);
            GridCells.HookCustomColumns(sqlGrid, (c, row) => RunRowButton(c, row, LoadSqlLists), def.ConnectionString);
            // 欄位的執行後動作：那一欄可以輸入，輸入完離開格子就執行 SQL，查出來的值帶進同一列（@名稱 那一列沒有的取畫面上的欄位）
            if (GridCells.EnableAfterSelectColumns(sqlGrid)) GridCells.HookAfterSelect(sqlGrid, def.ConnectionString, MasterValueOf);
        }
        listDef = def.Grids.FirstOrDefault(g => g.IsMasterList && !g.IsSqlList);
        if (listDef != null)
        {
            listGrid = CreateDetailGrid(listDef, def.ConnectionString);
            listGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            listGrid.MultiSelect = true;                     // 按住 Ctrl / Shift 可以選多筆，右鍵選單批次刪除、生效
            SetupListBatchMenu();
            SetupListSort();
            listGrid.SelectionChanged += (s, e) => OnListSelectionChanged();
            HookEditDialog(listGrid, EditMasterRow, () => ListInlineEnabled);
            GridCells.HookCustomColumns(listGrid, (c, row) =>
            {
                int index = results.Rows.IndexOf(row);
                if (index < 0) return;                       // 還沒存檔的新增列
                RunRowButton(c, row, () =>
                {
                    RefreshRows(new[] { index });            // 資料可能被 SQL 改過，重讀這一筆
                    SetMode(mode);
                });
            }, def.ConnectionString);
            if (listDef.AllowInsert) SetupListInsert();
            if (listDef.InlineEdit) SetupListInlineEdit();
            GridCells.HookPickers(listGrid, MasterValueOf, def.SourcePath, this, def.ConnectionString);
            // 空白處雙擊（還沒有資料時）也能開編輯視窗，才有地方按「新增」
            listGrid.DoubleClick += (s, e) =>
            {
                var hit = listGrid.HitTest(listGrid.PointToClient(MousePosition).X, listGrid.PointToClient(MousePosition).Y);
                if (hit.Type == DataGridViewHitTestType.None) EditMasterRow(-1);
            };
            // 有單頭清單時，新增、修改、刪除、首筆～末筆都移到雙擊後的編輯視窗
            foreach (ToolStripItem item in new ToolStripItem[] 
            { btnInsert, btnModify, btnDelete, sepNavigate, btnFirst, btnPrevious, btnNext, btnLast })
            {
                item.Visible = false;
            }
        }
        // Grid 的執行後動作：資料有變動就重算（例如 AMOUNT=SUM(金額)、標籤8=SUM(金額)）
        // 畫面欄位的公式有 SUM(清單欄位) 這類彙總：清單資料變動也重算
        bool fieldAggregates = def.Fields.Any(f => f.HasFormula && Formula.HasAggregate(f.Formula));
        foreach (var (g, grid) in AllGrids())
        {
            GridCells.HookDataChanged(grid, () =>
            {
                RunGridAfterChange(g, grid);
                if (fieldAggregates) RecalcFormulas();
            });
        }
        // 執行後動作的欄位名稱寫錯會一直算不出來：打開時檢查一次，有錯就提醒
        var afterChangeProblems = def.Grids.Where(g => !string.IsNullOrWhiteSpace(g.AfterChange))
            .SelectMany(g => GridCells.CheckAfterChange(g.AfterChange, inputs.Keys.Select(f => f.Column), def.Grids.SelectMany(x => x.Columns).Select(c => c.Column))
                .Select(p => $"「{g.Title ?? g.TableName}」{p}"))
            .ToList();
        if (afterChangeProblems.Count > 0)
            Shown += (s, e) => BeginInvoke(() => MessageBox.Show(this,
                "Grid 的執行後動作有欄位對不上，這幾行算不出來，請到畫面設計修正：" + Environment.NewLine + Environment.NewLine
                + string.Join(Environment.NewLine, afterChangeProblems), "執行後動作", MessageBoxButtons.OK, MessageBoxIcon.Warning));
        // 停靠在下方的 Grid：WinForms 是「後加入的先停靠（最外側）」，所以倒著加，
        // 讓先放的 Grid 在最下面，跟設計畫面一樣
        (GridDefinition Def, Control Host) topBottom = default;     // 最上面那個停靠在下方的 Grid（倒著加，第一個遇到的就是）
        foreach (var g in def.Grids.AsEnumerable().Reverse())
        {
            DataGridView grid = details.FirstOrDefault(p => p.Def == g)?.Grid ?? (g == listDef ? listGrid : sqlGrids.FirstOrDefault(x => x.Def == g).Grid);
            if (grid == null) continue;
            if (g.Dock == GridDock.Bottom)
            {
                grid.Dock = DockStyle.Bottom;
                grid.Height = g.Height;
            }
            var host = RoundedGridHost.Wrap(grid);              // 圓角外框（位置、停靠方式由外框接手）
            if (details.FirstOrDefault(p => p.Def == g)?.View is { } recordView)
            {
                host.Controls.Add(recordView);                   // 逐筆顯示蓋在 Grid 上面（單身輸入中才露出 Grid）
                recordView.BringToFront();
            }
            body.Controls.Add(host);
            if (g.Dock == GridDock.Bottom && topBottom.Host == null) topBottom = (g, host);
        }
        // 視窗比設計時高（例如開在 ERP 系統的分頁、放大視窗）：最上面那個停靠在下方的 Grid 往上長，
        // 上緣留在設計時的位置，不會整個掉到最下面、上面空一大塊；視窗比設計時矮就照設計的高度（捲動）
        if (topBottom.Host != null)
        {
            var (bottomDef, bottomHost) = topBottom;
            void FitBottom()
            {
                int extra = body.ClientSize.Height - def.Height;
                int height = bottomDef.Height + Math.Max(0, extra);
                if (bottomHost.Height != height) bottomHost.Height = height;
            }
            body.SizeChanged += (s, e) => FitBottom();
            FitBottom();
        }

        ClientSize = new Size(Math.Max(def.Width + 20, 820), def.Height + 40 + statusStrip.Height);

        // 沒有單頭資料表（只放 SQL 清單的畫面）：沒有資料可以查詢、新增、修改，只留「離開」，SQL 清單打開就查；
        // 有「在清單上直接修改」的 SQL 清單時留下修改、確定、取消（還是照畫面屬性「工具列按鈕」有沒有勾）
        if (!HasMasterTable)
        {
            bool inlineEdit = sqlGrids.Any(x => x.Def.IsInlineEditSqlList);
            foreach (ToolStripItem item in new ToolStripItem[] { btnQuery, btnInsert, btnModify, btnDelete, btnDetail, sepNavigate, btnFirst, btnPrevious, btnNext, btnLast, sepEdit, btnOk, btnCancel, sepExit })
                if (!inlineEdit || !(item == btnModify || item == sepEdit || item == btnOk || item == btnCancel))
                    item.Visible = false;
        }
        ApplyToolbarSetting();
        HookHeaderParams();

        if (pickMode) SetupPickMode();
        if (conditionMode) SetupConditionMode(matchAny);
        ShowCurrent();
        SetMode(Mode.Browse);
        // 查詢條件畫面：打開就是輸入條件
        if (conditionMode)
            Shown += (s, e) => BeginQuery();
        else
            Shown += (s, e) =>
            {
                // 開啟後直接新增（沒有新增權限時照一般方式打開）
                if (StartInsert && !pickMode && btnInsert.Enabled)
                    BeginInsert();
                // 有傳入參數時，打開後用同名的欄位當條件自動查詢
                else if (openParams.Keys.Any(k => def.Fields.Any(f => f.Column.Equals(k, StringComparison.OrdinalIgnoreCase))))
                    QueryByParams();
                // 畫面上沒有同名的單頭欄位，但單頭清單有同名的欄位：用清單欄位當條件查詢
                else if (HasMasterTable && ListParams().Count > 0)
                    RunQuery(ListParamCondition);
                // 只開編輯視窗卻沒有條件可查：不要查全部（會開到不相干的那筆）
                else if (EditWindowOnly)
                {
                    EndEditWindowOnly("傳入參數裡沒有這個畫面的欄位，找不到要開的那一筆。請檢查「雙擊開啟畫面」的「傳入參數」"
                                      + "（左邊要寫對方畫面的欄位名稱，例如 單號=@連結單號）。");
                    return;
                }
                // 沒有其他條件：打開就查全部（跟按「查詢」不輸入條件直接「確定」一樣，最多 5000 筆）
                else if (HasMasterTable)
                    RunQuery();
                if (EditWindowOnly) OpenEditWindowOnly();
                RunAllGridAfterChanges();                   // 清單加總計算：畫面顯示出來後再算一次，文字標籤一定會帶出結果
                if (def.Fields.Any(f => f.HasFormula && Formula.HasAggregate(f.Formula))) RecalcFormulas();   // 公式裡的 SUM(清單欄位)
            };
    }

    /// <summary>選取視窗：工具列最前面加「選取帶回」，視窗標題加上「選取：」</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 一起關掉這個畫面開的編輯視窗；有視窗還在輸入、使用者選擇不放棄時，主畫面也不關
        foreach (var (dialog, _) in editWindows.ToList())
        {
            if (dialog.IsDisposed) continue;
            dialog.Close();
            if (!dialog.IsDisposed)
            {
                e.Cancel = true;
                FocusEditWindow(dialog);
                return;
            }
        }
        base.OnFormClosing(e);
    }

    /// <summary>畫面屬性「工具列按鈕」沒勾的按鈕藏起來（只藏不顯示，原本就藏的不會打開）；一個都不剩就整條工具列不顯示</summary>
    private void ApplyToolbarSetting()
    {
        var hide = new List<ToolStripItem>();
        void Hide(ToolbarButtons flag, params ToolStripItem[] items)
        {
            if (!def.Toolbar.HasFlag(flag)) hide.AddRange(items);
        }
        Hide(ToolbarButtons.查詢, btnQuery);
        Hide(ToolbarButtons.新增, btnInsert);
        Hide(ToolbarButtons.修改, btnModify);
        Hide(ToolbarButtons.刪除, btnDelete);
        Hide(ToolbarButtons.單身, btnDetail);
        Hide(ToolbarButtons.首筆至末筆, sepNavigate, btnFirst, btnPrevious, btnNext, btnLast);
        Hide(ToolbarButtons.確定取消, sepEdit, btnOk, btnCancel);
        Hide(ToolbarButtons.離開, sepExit, btnExit);
        foreach (var item in hide) item.Visible = false;
        if (!toolStrip.Items.Cast<ToolStripItem>().Any(i => i.Available && i is not ToolStripSeparator) && !pickMode && !conditionMode)
            toolStrip.Visible = false;
    }

    /// <summary>有單頭資料表；false = 只放 SQL 清單的畫面</summary>
    private bool HasMasterTable => !string.IsNullOrWhiteSpace(def.TableName);

    private void SetupPickMode()
    {
        Text = "選取：" + def.Title;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        var btnPick = new ToolStripButton("選取帶回")
        {
            DisplayStyle = ToolStripItemDisplayStyle.Text,
            AutoSize = false,
            Size = new Size(80, 28),
            Font = new Font(toolStrip.Font, FontStyle.Bold),
            ToolTipText = "把目前選的資料帶回原來的畫面（在清單上雙擊也可以；帶回到 Grid 時可以用 Ctrl、Shift 多選）",
        };
        btnPick.Click += (s, e) => Pick();
        // SQL 清單上雙擊一列 = 選這筆帶回（只放 SQL 清單的畫面，或有資料表但沒有單頭清單、用 SQL 清單挑資料的畫面也一樣）
        foreach (var (_, grid) in sqlGrids)
        {
            var g = grid;
            g.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Pick(g); };
        }
        toolStrip.Items.Insert(0, btnPick);
        toolStrip.Items.Insert(1, new ToolStripSeparator());
        btnExit.Text = "取消";
    }

    /// <summary>查詢條件畫面：工具列只留「查詢」（確定）、「取消」與條件組合，視窗標題加上「查詢條件：」</summary>
    private void SetupConditionMode(bool matchAny)
    {
        Text = "查詢條件：" + def.Title;
        ShowInTaskbar = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        foreach (ToolStripItem item in toolStrip.Items) item.Visible = false;
        btnOk.Visible = btnCancel.Visible = true;
        btnOk.Text = "查詢";
        btnOk.ToolTipText = "依輸入的條件查詢，結果放到原來畫面的清單（Enter）";
        btnCancel.ToolTipText = "不查詢，關閉這個視窗（Esc）";
        cboMatch = new ToolStripComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            AutoSize = false,
            Size = new Size(160, 28),
            ToolTipText = "有填多個條件時：全部都要符合（AND），還是符合任一個就好（OR）",
        };
        cboMatch.Items.AddRange(new object[] { "全部符合（AND）", "任一符合（OR）" });
        cboMatch.SelectedIndex = matchAny ? 1 : 0;
        toolStrip.Items.Add(new ToolStripSeparator());
        toolStrip.Items.Add(new ToolStripLabel("條件："));
        toolStrip.Items.Add(cboMatch);
    }

    /// <summary>查詢條件畫面按「查詢」：把有填的條件與每個欄位的值帶回去，關閉視窗</summary>
    private void ReturnConditions()
    {
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        List<QueryCondition> conditions;
        try
        {
            conditions = CollectConditions();
            // 同一個欄位放了好幾個時，@欄位名稱 用第一個有填的值
            foreach (var f in def.Fields.Where(f => !f.IsCalculated))
            {
                object value = QueryParamValue(f, GetValue(f));
                if (!values.TryGetValue(f.Column, out var had) || had == DBNull.Value || had is string s && s == "")
                    values[f.Column] = value;
            }
        }
        catch (FormatException ex)
        {
            MessageBox.Show(ex.Message, "提醒");
            return;
        }
        ConditionResult = new ConditionResult { Conditions = conditions, MatchAny = cboMatch.SelectedIndex == 1, Values = values };
        DialogResult = DialogResult.OK;
    }

    /// <summary>
    /// 選取目前這筆，關閉選取視窗。從 SQL 清單帶回的情況：在 SQL 清單上雙擊（fromGrid）、只放 SQL 清單的畫面、
    /// 有資料表但沒有單頭清單（用 SQL 清單挑資料）、正在操作 SQL 清單；其他從單頭目前這筆帶回
    /// </summary>
    private void Pick(DataGridView fromGrid = null)
    {
        if (mode != Mode.Browse) return;
        if (fromGrid != null || !HasMasterTable || sqlGrids.Count > 0 && (listGrid == null || sqlGrids.Any(x => x.Grid.ContainsFocus)))
        {
            // 帶回 SQL 清單上選的那列（有多個清單時先看正在操作的那個）
            var grid = fromGrid ?? sqlGrids.Select(x => x.Grid).OrderByDescending(g => g.ContainsFocus)
                                           .FirstOrDefault(g => g.CurrentRow?.DataBoundItem is DataRowView);
            var row = (grid?.CurrentRow?.DataBoundItem as DataRowView)?.Row;
            if (row == null)
            {
                MessageBox.Show("請先在清單上選一筆資料。", "選取");
                return;
            }
            PickedRow = row;
            // 多選：選取的每一列（照清單上的順序）
            var selected = MultiPick
                ? grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.OwningRow).Distinct().OrderBy(r => r.Index)
                      .Select(r => (r.DataBoundItem as DataRowView)?.Row).Where(r => r != null).ToList()
                : new List<DataRow>();
            PickedRows = selected.Count > 0 ? selected : new[] { row };
            DialogResult = DialogResult.OK;
            return;
        }
        if (!HasCurrent)
        {
            MessageBox.Show("請先查詢並選一筆資料。", "選取");
            return;
        }
        PickedRow = results.Rows[current];
        var indexes = MultiPick ? SelectedRowIndexes() : new List<int>();
        PickedRows = indexes.Count > 0 ? indexes.Select(i => results.Rows[i]).ToList() : new[] { PickedRow };
        DialogResult = DialogResult.OK;
    }

    /// <summary>傳入參數裡跟欄位同名的，當查詢條件查一次</summary>
    private void QueryByParams()
    {
        BeginQuery();
        foreach (var f in def.Fields)
            if (openParams.TryGetValue(f.Column, out var value)) SetValue(f, value);
        RunQuery();
    }

    /// <summary>傳入參數裡跟單頭清單欄位同名的（自訂欄位、畫面欄位不算；清單 SQL 帶出的欄位要有清單 SQL 才算）</summary>
    private List<(GridColumnDefinition Column, object Value)> ListParams() =>
        listDef == null ? new()
        : listDef.Columns.Where(c => !c.ScreenOnly && (!c.FromListSql || !string.IsNullOrWhiteSpace(listDef.ListSql)) && openParams.ContainsKey(c.Column))
                         .Select(c => (c, openParams[c.Column])).ToList();

    /// <summary>單頭清單欄位 = 傳入參數的值（參數是空值時 IS NULL），多個用 AND</summary>
    private string ListParamCondition(DbCommand cmd)
    {
        var conditions = new List<string>();
        int i = 0;
        foreach (var (c, value) in ListParams())
        {
            string expr = c.IsJoin ? GridSql.Joined(Dialect, c.JoinAlias, c.SourceColumn) : GridSql.Base(Dialect, c.Column);
            if (value == null || value == DBNull.Value)
            {
                conditions.Add(expr + " IS NULL");
                continue;
            }
            conditions.Add($"{expr} = {Dialect.Param($"lp{i}")}");
            Dialect.AddParam(cmd, $"lp{i}", value);
            i++;
        }
        return string.Join(" AND ", conditions);
    }

    /// <summary>
    /// 輸入時 Esc = 取消；Enter：新增、修改時跳到下一個輸入框（最後一個輸入框再按 Enter：有單身就跳到單身，沒有就確定），
    /// 查詢時 = 開始查詢（像 4GL 的 accept / cancel）。
    /// 游標在單身 Grid 裡時不攔截，讓 Enter / Esc 照常在 Grid 裡換列、取消儲存格編輯
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool headerEditing = mode is Mode.Query or Mode.Insert or Mode.Modify;
        if (headerEditing && details.Any(p => p.Grid.ContainsFocus)) return base.ProcessCmdKey(ref msg, keyData);
        if (headerEditing && keyData == Keys.Escape) { CancelEdit(); return true; }
        if (headerEditing && keyData == Keys.Enter)
        {
            if (mode is Mode.Insert or Mode.Modify)
            {
                if (InputHelper.FocusNext(focusOrder, out bool last)) return true;
                if (!last && focusOrder.Any(c => c.ContainsFocus)) return base.ProcessCmdKey(ref msg, keyData);   // 多行文字框換行、下拉選單選取
                if (last && InlineDetail && details.Count > 0 && details[0].View == null)
                {
                    details[0].Grid.Focus();
                    return true;
                }
            }
            Accept();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>新增、修改單頭時，單身也可以直接在 Grid 輸入，按「確定」跟單頭一起存</summary>
    private bool InlineDetail => HasDetail && (mode == Mode.Insert ? perm.Insert : mode == Mode.Modify && perm.Modify);

    // ================= 模式與按鈕狀態 =================

    private bool HasKey => def.MasterKeys.Count > 0;
    /// <summary>這個畫面連的資料庫的 SQL 方言</summary>
    private DbDialect Dialect => def.Dialect;
    private bool HasCurrent => current >= 0 && current < results.Rows.Count;

    private void SetMode(Mode newMode)
    {
        mode = newMode;
        if (mode != Mode.Query) customQuery = null;
        bool browsing = mode == Mode.Browse;
        btnQuery.Enabled = browsing;
        // 權限：沒有新增 / 修改 / 刪除權限的按鈕不能按（單身輸入算修改）
        btnInsert.Enabled = browsing && perm.Insert;
        // 只有 SQL 清單（在清單上直接修改）的畫面：沒有主資料表也可以按修改
        btnModify.Enabled = browsing && perm.Modify && (HasCurrent && HasKey || !HasMasterTable && sqlGrids.Any(x => x.Def.IsInlineEditSqlList));
        btnDelete.Enabled = browsing && HasCurrent && HasKey && perm.Delete;
        btnDetail.Enabled = browsing && HasCurrent && HasDetail && perm.Modify;
        if (listGrid != null)
        {
            listGrid.Enabled = browsing;                          // 輸入中不能切換單頭
            listGrid.AllowUserToAddRows = CanInsertInList;
        }
        foreach (var part in details)
        {
            // 新增、修改單頭時單身也可以一起輸入；逐筆顯示的單身只有按「單身」才換成 Grid 輸入，修改單頭時保持逐筆顯示
            bool detailEditing = mode == Mode.Detail || InlineDetail && part.View == null;
            part.Grid.ReadOnly = !detailEditing;
            part.Grid.AllowUserToAddRows = detailEditing;
            part.Grid.AllowUserToDeleteRows = detailEditing;
            part.Grid.BackgroundColor = detailEditing ? SystemColors.Window : SystemColors.Control;
            part.View?.SetEditing(detailEditing);                              // 逐筆顯示：輸入中換回 Grid 多筆一起輸入
            // 只顯示、自動編號、關聯欄位（自動帶單頭的值）、有公式的欄位不能輸入
            foreach (DataGridViewColumn col in part.Grid.Columns)
                if (col.Tag is GridColumnDefinition c && (c.NoEntry || c.IsIdentity || c.HasFormula || IsLinkColumn(part, c.Column)))
                    col.ReadOnly = true;
        }
        // SQL 清單「在清單上直接修改」：修改時，存回資料表裡有的欄位可以改
        foreach (var (g, grid) in sqlGrids.Where(x => x.Def.IsInlineEditSqlList))
        {
            bool editing = mode == Mode.Modify && perm.Modify;
            var editable = editing ? InlineEditColumns(g) : new HashSet<string>();
            bool afterSelect = g.Columns.Any(GridCells.HasAfterSelect);           // 有執行後動作的欄位一直可以輸入
            grid.ReadOnly = editable.Count == 0 && !afterSelect;
            grid.BackgroundColor = editable.Count > 0 ? SystemColors.Window : SystemColors.Control;
            foreach (DataGridViewColumn col in grid.Columns)
            {
                bool can = col.Tag is GridColumnDefinition c && (editable.Contains(c.Column) || GridCells.HasAfterSelect(c));
                col.ReadOnly = !can;
                col.DefaultCellStyle.BackColor = can ? Color.LightYellow : Color.Empty;
                if (can && grid.DataSource is DataTable t && t.Columns.Contains(col.DataPropertyName)) t.Columns[col.DataPropertyName].ReadOnly = false;
            }
        }
        btnFirst.Enabled = btnPrevious.Enabled = browsing && current > 0;
        btnNext.Enabled = btnLast.Enabled = browsing && current < results.Rows.Count - 1;
        btnOk.Enabled = btnCancel.Enabled = !browsing || HasUnsavedListChanges;   // 清單上直接改了還沒存：確定 = 存檔、取消 = 放棄
        btnExit.Enabled = browsing;

        foreach (var f in def.Fields.Where(f => !f.IsTextLabel))        // 文字標籤一直是顯示文字，不用切換能不能輸入
        {
            // 查詢時每個欄位都能下條件（計算欄位除外）；新增、修改時 NOENTRY、唯讀、自動編號、單頭 JOIN 與有公式的欄位不能輸入（唯讀、公式的值照樣存檔），修改時主鍵也不能改
            bool editable = f.IsVariable && !f.HasFormula ? !f.IsReadOnly && !f.NoEntry : mode switch   // 自建欄位一直可以輸入
            {
                Mode.Query => !f.IsCalculated,
                Mode.Insert => !f.NoEntry && !f.IsIdentity && !f.IsReadOnly && !f.IsJoin && !f.HasFormula && !f.QueryOnly,
                Mode.Modify => !f.NoEntry && !f.IsIdentity && !f.IsKey && !f.IsReadOnly && !f.IsJoin && !f.HasFormula && !f.QueryOnly,
                _ => f.BrowseInput && !f.IsCalculated && !f.QueryOnly,     // 瀏覽時可輸入（列印用）：不存檔
            };
            if (inputs[f] is TextBox tb) tb.ReadOnly = !editable;
            else inputs[f].Enabled = editable;
            // 必填的日期欄位平常沒有勾選框；查詢時要能不勾（不當條件），所以查詢時一律顯示、預設不勾
            if (inputs[f] is DateTimePicker dtp && TypeHelper.IsDate(f.DataType) && !f.IsNullable && dtp.ShowCheckBox != (mode == Mode.Query))
            {
                dtp.ShowCheckBox = mode == Mode.Query;
                if (dtp.ShowCheckBox) dtp.Checked = false;
            }
        }

        lblMode.Text = mode switch
        {
            Mode.Query when conditionMode => "輸入查詢條件（文字可用 * 或 ? 萬用字元），按「查詢」或 Enter 帶回原畫面查詢，Esc 取消",
            Mode.Query when customQuery != null => $"查詢：輸入條件後，再按一次「{customQuery.Text}」、「確定」或 Enter 開始查詢，Esc 取消",
            Mode.Query => "查詢：輸入條件（文字可用 * 或 ? 萬用字元），按「確定」或 Enter 開始查詢，Esc 取消",
            Mode.Insert => "新增：輸入資料後按「確定」存檔，Esc 取消",
            Mode.Modify => "修改：改完後按「確定」存檔，Esc 取消",
            Mode.Detail => "單身：在下方 Grid 新增（最後一列）、修改、刪除（選列後按 Delete）明細，按「確定」存檔、「取消」放棄",
            _ => HasKey || !HasMasterTable ? "" : "這個畫面沒有設定主鍵，只能查詢與新增",   // 只放 SQL 清單的畫面不提示
        };
        lblPosition.Text = HasCurrent ? $"第 {current + 1} / {results.Rows.Count} 筆" : "";
        // 選取視窗按鈕（有回傳對應）要在輸入中才能按，帶回的值填進正在輸入的欄位；帶回到 Grid 的要在單身可以輸入時
        foreach (var (b, button) in customButtons)
            button.Enabled = ButtonRunner.Allowed(b, perm)                 // 按鈕「需要的權限」：沒有就一直是灰的
                && (ButtonRunner.IsGridPicker(b) ? mode == Mode.Detail || InlineDetail
                    : ButtonRunner.IsPicker(b) ? mode is Mode.Insert or Mode.Modify or Mode.Query
                    // 「先存檔再執行」的執行SQL：瀏覽時也能直接對目前這筆執行
                    : IsActionEnabled(ActionOf(b)) || StandaloneSql(b) && mode == Mode.Browse
                    || b.SaveBeforeRun &&ActionOf(b) == ButtonAction.執行SQL && canRunSql && HasMasterTable && mode == Mode.Browse && HasCurrent);
        RecalcFormulas();                                  // 進入新增、修改時算出有公式的欄位；查詢時清空計算欄位
        foreach (var (g, grid) in AllGrids()) RunGridAfterChange(g, grid);   // 進入新增、修改時把 Grid 的加總填進資料表欄位
        if (mode == Mode.Detail) details[0].Grid.Focus();
        else if (!browsing) InputHelper.FocusFirst(focusOrder);           // 游標放在第一個可以輸入的欄位（照畫面位置）
    }

    // ================= 按鈕動作 =================

    private void BeginQuery(ButtonDefinition custom = null)
    {
        ClearInputs();
        ClearDetail();
        SetMode(Mode.Query);
        customQuery = custom;
        SetMode(Mode.Query);                               // 再設一次，更新狀態列與按鈕
    }

    private void BeginInsert()
    {
        ClearInputs();
        ClearDetail();
        if (HasDetail && perm.Insert)
            foreach (var part in details) LoadDetail(part, empty: true);          // 單身可以跟單頭一起輸入：先放空白的明細
        DefaultValue.FillInputs(inputs, def.ConnectionString);                   // 欄位的預設值（可以是 SQL）
        NumberRule.FillInputs(inputs, def.ConnectionString, def.FullTableName);   // 有編號規則的欄位自動帶入下一個編號
        FillParams();                                                             // 別的畫面開啟時帶進來的值（例如廠商編號）直接帶入
        SetMode(Mode.Insert);
        QueueJoinRefresh(def.Joins);                                              // 預設值帶到關聯欄位時，JOIN 欄位跟著帶出來
    }

    /// <summary>輸入查詢條件或新單頭時，先清掉上一筆的單身，避免看起來像是這筆的明細</summary>
    private void ClearDetail()
    {
        foreach (var part in details)
        {
            part.Table = new DataTable();
            part.Grid.DataSource = part.Table;
        }
    }

    /// <summary>修改前先重讀這筆資料，確保改的是資料庫裡最新的內容</summary>
    private void BeginModify()
    {
        if (!HasMasterTable)                               // 只有 SQL 清單的畫面：直接在清單上改
        {
            if (sqlGrids.Any(x => x.Def.IsInlineEditSqlList)) SetMode(Mode.Modify);
            return;
        }
        if (!HasCurrent) return;
        if (!RefreshCurrentRow())
        {
            MessageBox.Show("這筆資料已不存在，可能已被其他人刪除。", "修改");
            RemoveCurrentRow();
            return;
        }
        SetMode(Mode.Modify);
        DefaultValue.FillInputs(inputs, def.ConnectionString, modify: true);   // 修改人、修改日期等「修改時的值」
    }

    private void Accept()
    {
        if (mode == Mode.Browse && listGrid != null && HasUnsavedListChanges)
        {
            // 清單上直接改的資料存檔、正在輸入的新增列新增
            if (listEditedRows.Count > 0) SaveListInlineEdits();
            if (listDef.AllowInsert) CommitListInsert();
            return;
        }
        switch (mode)
        {
            case Mode.Query when conditionMode: ReturnConditions(); break;
            case Mode.Query when customQuery != null: RunCustomQuery(customQuery); break;
            case Mode.Query: RunQuery(); break;
            case Mode.Insert: InsertRecord(); break;
            case Mode.Modify: UpdateRecord(); break;
            case Mode.Detail: SaveDetail(); break;
        }
    }

    /// <summary>取消：放棄輸入，回到原本顯示的那筆</summary>
    private void CancelEdit()
    {
        if (mode == Mode.Browse && listGrid != null && HasUnsavedListChanges) { DiscardListInlineEdits(); return; }   // 清單上直接改的資料不存，還原
        if (conditionMode)                                 // 查詢條件畫面：取消 = 不查詢，關閉
        {
            DialogResult = DialogResult.Cancel;
            return;
        }
        bool inline = mode == Mode.Modify && sqlGrids.Any(x => x.Def.IsInlineEditSqlList);
        ShowCurrent();
        SetMode(Mode.Browse);
        if (inline) LoadSqlLists();                         // 清單上直接改的值放棄，重新查
    }

    private void MoveTo(int index)
    {
        if (index < 0 || index >= results.Rows.Count) return;
        current = index;
        ShowCurrent();
        SetMode(Mode.Browse);
    }

    // ================= 查詢 =================

    /// <summary>有輸入的欄位當條件，查出符合的資料，顯示第一筆</summary>
    private void RunQuery() => RunQuery(BuildQueryCondition);

    /// <summary>buildWhere 組出條件（不含 WHERE；格式不對丟 FormatException），查出符合的資料，顯示第一筆</summary>
    private void RunQuery(Func<DbCommand, string> buildWhere)
    {
        using var cmd = Dialect.CreateCommand();
        string where;
        try
        {
            where = buildWhere(cmd);
        }
        catch (FormatException ex)
        {
            MessageBox.Show(ex.Message, "提醒");
            return;
        }

        // 排序：主鍵；沒有主鍵用第一個單頭欄位，畫面上沒有單頭欄位（只放單頭清單）時用清單的第一個欄位
        var orderColumns = HasKey ? def.MasterKeys.Select(k => GridSql.Base(Dialect, k.Column)).ToList()
            : def.Fields.Where(f => !f.IsCalculated).Take(1).Select(MasterExpr)
                 .Concat(listDef?.Columns.Where(c => !c.IsJoin).Take(1).Select(c => GridSql.Base(Dialect, c.Column)) ?? Enumerable.Empty<string>())
                 .Take(1).ToList();
        // 清單沒顯示的 JOIN 欄位先不查（條件有用到的 JOIN 照樣 JOIN），開編輯視窗時再補讀
        var skip = ListOnlyJoins().Where(a => !where.Contains(Dialect.Quote(a) + ".")).ToHashSet();
        // 單頭清單有「清單 SQL」：資料來自自己寫的 SELECT（當子查詢，別名 T0），查詢條件、排序、JOIN 套在外層
        string listFrom = null, listCte = "";
        if (!string.IsNullOrWhiteSpace(listDef?.ListSql))
        {
            try
            {
                (listCte, listFrom) = PrepareListSql(cmd);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                MessageBox.Show("清單 SQL：" + ex.Message, "提醒");
                return;
            }
        }
        // 清單 SQL 已經帶出 JOIN 的欄位：外層只 JOIN 查詢條件有用到的，和清單 SQL 沒帶出來的 JOIN 欄位（之後才 JOIN 的）
        if (listFrom != null)
        {
            var missing = ListSqlMissingJoins();
            skip = def.Joins.Select(j => j.Alias).Where(a => !where.Contains(Dialect.Quote(a) + ".") && !missing.Contains(a)).ToHashSet();
        }
        cmd.CommandText = listCte + $"SELECT {Dialect.Top(5000)}{SelectColumns(skip, listFrom != null)} FROM {MasterFrom(skip, listFrom)}"
                        + (where != "" ? " WHERE " + where : "")
                        + (orderColumns.Count > 0 ? " ORDER BY " + string.Join(", ", orderColumns) : "")
                        + Dialect.Limit(5000);
        LoadResults(cmd, partial: listFrom == null && skip.Count > 0);
    }

    /// <summary>
    /// 單頭清單的「清單 SQL」準備成子查詢：@名稱 參數加到 cmd（畫面欄位、開啟時的傳入參數、系統參數），
    /// 回傳要放在整句最前面的 WITH（沒有就是空字串）和子查詢（「(SELECT …)」，不含別名）。格式不對丟 InvalidOperationException / FormatException
    /// </summary>
    private (string Cte, string Subquery) PrepareListSql(DbCommand cmd)
    {
        var (prepared, parameters) = Dialect.PrepareUserSql(listDef.ListSql);
        string cte;
        (cte, prepared) = SqlList.SplitCte(prepared);          // WITH … AS (…) 放在整句最前面
        var valueOf = SysParams.With(name =>
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            return openParams.TryGetValue(name, out var v) ? v : null;
        });
        foreach (var (name, parameter) in parameters) Dialect.AddParam(cmd, parameter, valueOf(name) ?? DBNull.Value);
        return (cte, SqlList.Subquery(Dialect, prepared));
    }

    /// <summary>
    /// 用主鍵重讀單筆時的單頭來源。單頭 JOIN 的關聯欄位是清單 SQL 帶出來、單頭資料表沒有的欄位時
    /// （例如清單 SQL 從明細帶出 員工編號，再用 員工編號=工號 JOIN 員工資料），只用單頭資料表會「無效的資料行名稱」：
    /// 改成「單頭資料表 LEFT JOIN 清單 SQL（用主鍵對應）」包成子查詢當 T0，資料表欄位照舊取資料表的最新值，再補上清單 SQL 才有的欄位。
    /// 不需要時回傳 ("", null) = 照舊直接用單頭資料表
    /// </summary>
    private (string Cte, string From) ReloadSource(DbCommand cmd)
    {
        if (string.IsNullOrWhiteSpace(listDef?.ListSql) || !HasKey) return ("", null);
        var output = SqlList.OutputColumns(listDef.ListSql);
        if (output == null) return ("", null);                                  // SELECT * 看不出帶出哪些欄位
        var extra = output.Where(c => !TableHas(c)).ToList();                   // 清單 SQL 才有、資料表沒有的欄位
        if (extra.Count == 0) return ("", null);
        // 用得到的單頭 JOIN（跟 MasterFrom 一樣：單頭欄位、清單欄位用到的），關聯欄位有沒有用到清單 SQL 才有的欄位
        var used = def.Fields.Select(f => f.JoinAlias).Concat(listDef.Columns.Select(c => c.JoinAlias))
                      .Where(a => !string.IsNullOrEmpty(a)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extraSet = extra.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool needed = def.Joins.Where(j => used.Contains(j.Alias))
                         .Any(j => j.Links.Any(l => extraSet.Contains(l.Master))
                                || !string.IsNullOrWhiteSpace(j.OnSql) && extra.Any(c => j.OnSql.Contains(c, StringComparison.OrdinalIgnoreCase)));
        if (!needed) return ("", null);

        var (cte, list) = PrepareListSql(cmd);
        const string table = "B0", listAlias = "L0";
        string on = string.Join(" AND ", def.MasterKeys.Select(k => $"{Dialect.Quote(table)}.{Dialect.Quote(k.Column)} = {Dialect.Quote(listAlias)}.{Dialect.Quote(k.Column)}"));
        string columns = $"{Dialect.Quote(table)}.*" + string.Concat(extra.Select(c => $", {Dialect.Quote(listAlias)}.{Dialect.Quote(c)}"));
        return (cte, $"(SELECT {columns} FROM {def.FullTableName}{Dialect.TableAlias(table)} LEFT JOIN {list}{Dialect.TableAlias(listAlias)} ON {on})");
    }

    /// <summary>
    /// 自訂查詢：執行按鈕設定的 SELECT，@欄位名稱 帶入畫面輸入框的值
    /// （文字欄位沒填 = 空字串，LIKE '%' + @x + '%' 才會查全部；其他型別沒填 = NULL）
    /// </summary>
    private void RunCustomQuery(ButtonDefinition b)
    {
        if (string.IsNullOrWhiteSpace(b.Sql))
        {
            MessageBox.Show($"按鈕「{b.Text}」還沒有設定 SQL。", "提醒");
            return;
        }
        RunSelect(b.Sql, name =>
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            return field == null ? DBNull.Value : QueryParamValue(field, GetValue(field));
        });
    }

    /// <summary>執行使用者寫的 SELECT，結果放到單頭（清單）；@名稱 的值由 valueOf 提供（格式不對丟 FormatException）</summary>
    private void RunSelect(string userSql, Func<string, object> valueOf)
    {
        valueOf = SysParams.With(valueOf);                    // @登入帳號、@登入姓名
        var (sql, parameters) = Dialect.PrepareUserSql(userSql);     // @欄位名稱 轉成這個資料庫的參數寫法
        using var cmd = Dialect.CreateCommand(sql: sql);
        try
        {
            foreach (var (name, parameter) in parameters)
                Dialect.AddParam(cmd, parameter, valueOf(name));
        }
        catch (FormatException ex)
        {
            MessageBox.Show(ex.Message, "提醒");
            return;
        }
        LoadResults(cmd);
    }

    /// <summary>查詢用的 @參數值：文字欄位沒填 = 空字串（LIKE '%' + @x + '%' 才會查全部），其他型別沒填 = NULL</summary>
    private static object QueryParamValue(FieldDefinition field, object value) =>
        value == DBNull.Value && TypeHelper.IsString(field.DataType) ? "" : value;

    /// <summary>
    /// 開啟查詢條件畫面：在條件畫面輸入條件按「查詢」後，先清空清單，再依條件查本畫面的資料表。
    /// 按鈕有填 SQL 時改執行那個 SELECT，@欄位名稱 帶入條件畫面上的值
    /// </summary>
    private void QueryByConditionForm(ButtonDefinition b)
    {
        var input = ButtonRunner.AskConditions(b, def.SourcePath, this);
        if (input == null) return;                                    // 取消
        if (!HasMasterTable)
        {
            FilterSqlLists(b, input);
            return;
        }
        results = new DataTable();                                   // 先清空清單，查詢失敗時也不會留著上一次的結果
        current = -1;
        ShowCurrent();
        SetMode(Mode.Browse);
        if (!string.IsNullOrWhiteSpace(b.Sql))
        {
            RunSelect(b.Sql, name => input.Values.TryGetValue(name, out var v) ? v : DBNull.Value);
            return;
        }
        RunQuery(cmd => QueryCondition.ToSql(input.Conditions, cmd, Dialect, c => ColumnExpr(c.Field.Column), input.MatchAny));
    }

    /// <summary>
    /// 只放 SQL 清單的畫面：先清空清單，重查後只留下符合條件的資料列（條件畫面的欄位名稱要跟清單 SELECT 出來的欄位一樣）。
    /// 在程式裡篩選，後台寫的 SELECT（GROUP BY、ORDER BY、@參數）不用改。按鈕有填 SQL 時改把那個 SELECT 的結果放到第一個清單
    /// </summary>
    private void FilterSqlLists(ButtonDefinition b, ConditionResult input)
    {
        foreach (var (_, grid) in sqlGrids) grid.DataSource = null;
        if (!string.IsNullOrWhiteSpace(b.Sql))
        {
            try
            {
                sqlGrids[0].Grid.DataSource = SqlList.Load(def.ConnectionString, b.Sql, name => input.Values.TryGetValue(name, out var v) ? v : DBNull.Value);
            }
            catch (Exception ex)
            {
                MessageBox.Show("查詢失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        else
        {
            LoadSqlLists();
            foreach (var (g, grid) in sqlGrids)
            {
                if (grid.DataSource is not DataTable table) continue;      // 讀取失敗（LoadSqlLists 已經提醒過）
                var missing = input.Conditions.Select(c => c.Field.Column).Distinct(StringComparer.OrdinalIgnoreCase)
                                   .Where(c => !table.Columns.Contains(c)).ToList();
                if (missing.Count > 0)
                {
                    MessageBox.Show($"「{g.Title}」的 SQL 沒有這些欄位，不能當條件：{string.Join("、", missing)}", "提醒");
                    grid.DataSource = table.Clone();
                    continue;
                }
                var filtered = table.Clone();
                foreach (DataRow row in table.Rows)
                    if (input.Conditions.Count == 0
                        || (input.MatchAny ? input.Conditions.Any(c => c.Matches(row[c.Field.Column])) : input.Conditions.All(c => c.Matches(row[c.Field.Column]))))
                        filtered.ImportRow(row);
                grid.DataSource = filtered;
            }
        }
        if (sqlGrids.All(x => x.Grid.DataSource is not DataTable t || t.Rows.Count == 0)) MessageBox.Show("查無資料。", "查詢");
    }

    /// <summary>
    /// 條件畫面的欄位名稱對到本畫面的寫法：本畫面的單頭欄位（含單頭 JOIN）、單頭清單的 JOIN 欄位，都沒有就當單頭資料表的欄位
    /// </summary>
    private string ColumnExpr(string column)
    {
        var field = def.Fields.FirstOrDefault(f => !f.IsCalculated && f.Column.Equals(column, StringComparison.OrdinalIgnoreCase));
        if (field != null) return MasterExpr(field);
        var listColumn = listDef?.Columns.FirstOrDefault(c => c.IsJoin && c.Column.Equals(column, StringComparison.OrdinalIgnoreCase));
        if (listColumn != null) return GridSql.Joined(Dialect, listColumn.JoinAlias, listColumn.SourceColumn);
        return GridSql.Base(Dialect, column);
    }

    /// <summary>執行查詢，結果放到單頭（清單），顯示第一筆；quiet = 不跳「查無資料」之類的提醒（重新整理用）</summary>
    private void LoadResults(DbCommand cmd, bool quiet = false, bool partial = false)
    {
        // 記下這次的查詢，別的畫面存檔後用同樣的條件重新整理
        lastQuery = (cmd.CommandText, cmd.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToList(), partial);
        DataTable table;
        try
        {
            // 背景查詢，久一點就顯示「查詢中…」（可以取消）
            table = Loading.Run(this, "查詢中…", () =>
            {
                using var conn = Dialect.Open(def.ConnectionString);
                cmd.Connection = conn;
                return Dialect.Fill(cmd);
            }, cancel: cmd.Cancel);
        }
        catch (OperationCanceledException)
        {
            return;                                        // 使用者按了取消：保留原本的清單
        }
        catch (Exception ex)
        {
            MessageBox.Show("查詢失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        results = table;
        partialRows = null;
        if (partial)
        {
            // 沒查的欄位先放空的欄位，補讀時才有地方放
            foreach (var c in listDef.Columns.Where(c => c.IsJoin && !table.Columns.Contains(c.Column)))
                table.Columns.Add(c.Column, typeof(object));
            partialRows = table.Rows.Cast<DataRow>().ToHashSet();
        }
        current = table.Rows.Count > 0 ? 0 : -1;
        ShowCurrent();
        SetMode(Mode.Browse);
        if (quiet) return;
        if (table.Rows.Count == 0)
            MessageBox.Show(listGrid == null && def.Fields.Any(f => !f.IsJoin && openParams.ContainsKey(f.Column)) && perm.Insert
                ? "查無資料。按「新增」可以建立一筆（帶進來的值會自動填入）。" : "查無資料。", "查詢");
        else if (table.Rows.Count >= 5000) MessageBox.Show("資料超過 5000 筆，只取前 5000 筆，請縮小查詢條件。", "查詢");
    }

    /// <summary>組出查詢條件（類似 4GL 的 CONSTRUCT）：文字欄位有 * 或 ? 時用 LIKE，否則用 =；單頭 JOIN 欄位用關聯資料表的欄位當條件</summary>
    private string BuildQueryCondition(DbCommand cmd) =>
        QueryCondition.ToSql(CollectConditions(), cmd, Dialect, c => MasterExpr(c.Field));

    /// <summary>輸入框有填值的欄位轉成查詢條件；格式不對時丟 FormatException</summary>
    private List<QueryCondition> CollectConditions()
    {
        var conditions = new List<QueryCondition>();
        foreach (var f in def.Fields.Where(f => !f.IsCalculated))       // 計算欄位不是資料表的欄位，不能當條件
        {
            Control c = inputs[f];
            // 查詢方式 = 大於等於 / 小於等於（區間查詢）
            QueryOp? range = f.QueryCompare switch { QueryCompare.大於等於 => QueryOp.GreaterEqual, QueryCompare.小於等於 => QueryOp.LessEqual, _ => null };
            if (c is TextBox tb && tb.Text.Trim() != "")
            {
                string text = tb.Text.Trim();
                if (TypeHelper.IsString(f.DataType) && f.QueryCompare == QueryCompare.包含)
                    conditions.Add(new(f, QueryOp.Like, "%" + text.Replace('*', '%').Replace('?', '_') + "%"));
                else if (TypeHelper.IsString(f.DataType) && range != null)
                    conditions.Add(new(f, range.Value, text));
                else if (TypeHelper.IsString(f.DataType))
                {
                    bool wildcard = text.Contains('*') || text.Contains('?');
                    conditions.Add(wildcard ? new(f, QueryOp.Like, text.Replace('*', '%').Replace('?', '_')) : new(f, QueryOp.Equal, text));
                }
                else
                {
                    object value;
                    try
                    {
                        value = TypeHelper.Parse(text, f.DataType);
                    }
                    catch (Exception)
                    {
                        throw new FormatException($"「{f.Label}」的查詢條件格式不正確：{text}");
                    }
                    // 日期只輸入到日（畫面也只顯示日期）：只比對日期部分，不管時間
                    DateTime day = default;
                    bool dateOnly = TypeHelper.IsDate(f.DataType) && DateTime.TryParse(text, out day) && day.TimeOfDay == TimeSpan.Zero;
                    if (range != null)
                        conditions.Add(new(f, range.Value, dateOnly ? day : value));
                    else if (dateOnly)
                        conditions.Add(new(f, QueryOp.SameDate, day));
                    else
                        conditions.Add(new(f, QueryOp.Equal, value));
                }
            }
            else if (c is DateTimePicker dtp && dtp.ShowCheckBox && dtp.Checked)
            {
                // 文字、數字欄位存的是日期格式文字（例如 yyyyMMdd），直接用同樣格式的文字比對
                conditions.Add(TypeHelper.IsDate(f.DataType) ? new(f, range ?? QueryOp.SameDate, dtp.Value.Date)
                                                             : new(f, range ?? QueryOp.Equal, InputHelper.GetValue(f, c)));
            }
            else if ((c is ComboBox || c is RadioGroup) && InputHelper.GetValue(f, c) is var comboValue && comboValue != DBNull.Value
                     && !(comboValue is string cs && cs == ""))
            {
                // 下拉選單有選值就當條件（選空白 = 不限）
                conditions.Add(new(f, QueryOp.Equal, comboValue));
            }
        }
        return conditions;
    }

    // ================= 後台設計的按鈕 =================

    /// <summary>按鈕能不能按：內建動作跟工具列對應的按鈕一樣；執行SQL、開啟畫面只在瀏覽時可以按</summary>
    private bool IsActionEnabled(ButtonAction action) => action switch
    {
        ButtonAction.查詢 => btnQuery.Enabled,
        ButtonAction.新增 => btnInsert.Enabled,
        ButtonAction.修改 => btnModify.Enabled,
        ButtonAction.刪除 => btnDelete.Enabled,
        ButtonAction.首筆 => btnFirst.Enabled,
        ButtonAction.上筆 => btnPrevious.Enabled,
        ButtonAction.下筆 => btnNext.Enabled,
        ButtonAction.末筆 => btnLast.Enabled,
        ButtonAction.確定 => btnOk.Enabled,
        ButtonAction.取消 => btnCancel.Enabled,
        ButtonAction.單身 => btnDetail.Enabled,
        ButtonAction.離開 => btnExit.Enabled,
        ButtonAction.自訂查詢 => mode == Mode.Browse || mode == Mode.Query,
        // 執行SQL 在新增、修改中可以按（例如取號、更名）；有單頭清單時瀏覽中也能按（對清單上選的每一列各執行一次）；
        // 只放 SQL 清單的畫面沒有新增、修改，瀏覽時就能按（對清單上選的資料執行）
        // 查詢模式（輸入條件中）也可以按：清單上的資料還在，打勾後不用先離開查詢
        ButtonAction.執行SQL => (HasMasterTable ? mode is Mode.Insert or Mode.Modify || mode is Mode.Browse or Mode.Query && (listGrid != null && HasCurrent || sqlGrids.Count > 0)
                                               : mode == Mode.Browse) && canRunSql,
        ButtonAction.列印報表 => mode == Mode.Browse && perm.Print,
        ButtonAction.開啟查詢條件畫面 => mode == Mode.Browse && (HasMasterTable || sqlGrids.Count > 0),
        _ => mode == Mode.Browse,
    };

    /// <summary>動作設成「查詢」但有寫 SELECT 的按鈕：當成「自訂查詢」（不然寫的 SQL 不會用到）</summary>
    private static ButtonAction ActionOf(ButtonDefinition b) =>
        b.Action == ButtonAction.查詢 && b.Sql?.TrimStart() is { } sql
        && (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase))
            ? ButtonAction.自訂查詢 : b.Action;

    private void RunButton(ButtonDefinition b)
    {
        if (!ButtonRunner.CheckAllowed(b, perm)) return;
        // 自訂查詢的第一下只是進入輸入條件，不用確認；SQL 沒用到畫面上的欄位時沒有條件可輸入，按一下就查
        bool oneStep = ActionOf(b) == ButtonAction.自訂查詢 && !UsesScreenFields(b.Sql);
        bool startingQuery = ActionOf(b) == ButtonAction.自訂查詢 && !oneStep && !(mode == Mode.Query && customQuery == b);
        if (!startingQuery && !PassesPreCheck(b)) return;
        if (!startingQuery && !ButtonRunner.Confirm(b)) return;
        // 「執行後動作」：先對選取的資料執行 SQL，成功了才做後續的動作（例如開啟畫面）
        IReadOnlyDictionary<string, object> preResult = null;
        if (!startingQuery && !string.IsNullOrWhiteSpace(b.PreActionSql))
        {
            if (!canRunSql)
            {
                MessageBox.Show($"你沒有這個畫面的編修權限，不能執行按鈕「{b.Text}」。", "提醒");
                return;
            }
            if (!RunSqlOnSelection(b, b.PreActionSql, quiet: true, values => preResult = values)) return;
        }
        switch (ActionOf(b))
        {
            case ButtonAction.查詢: BeginQuery(); break;
            case ButtonAction.自訂查詢:
                if (oneStep || (mode == Mode.Query && customQuery == b)) RunCustomQuery(b);   // 第二下（或不用輸入條件）：查詢
                else BeginQuery(b);                                                         // 第一下：輸入條件
                break;
            case ButtonAction.新增: BeginInsert(); break;
            case ButtonAction.修改: BeginModify(); break;
            case ButtonAction.刪除: DeleteRecord(); break;
            case ButtonAction.首筆: MoveTo(0); break;
            case ButtonAction.上筆: MoveTo(current - 1); break;
            case ButtonAction.下筆: MoveTo(current + 1); break;
            case ButtonAction.末筆: MoveTo(results.Rows.Count - 1); break;
            case ButtonAction.確定: Accept(); break;
            case ButtonAction.取消: CancelEdit(); break;
            case ButtonAction.單身: BeginDetail(); break;
            case ButtonAction.離開: Close(); break;
            case ButtonAction.執行SQL:
                if (b.SaveBeforeRun && HasMasterTable && mode is Mode.Insert or Mode.Modify && !SaveBeforeRun(b)) break;
                RunCustomSql(b);
                break;
            case ButtonAction.開啟畫面: OpenOtherForm(b, preResult); break;
            case ButtonAction.列印報表: PrintReport(b); break;
            case ButtonAction.開啟查詢條件畫面: QueryByConditionForm(b); break;
        }
    }

    /// <summary>Grid 的 @名稱 同一列沒有時：取單頭畫面上的欄位、目前這筆、開啟時的傳入參數</summary>
    private object MasterValueOf(string name)
    {
        var field = def.Fields.FirstOrDefault(f => !f.IsCalculated && f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (field != null && inputs.ContainsKey(field)) return GetValue(field);
        if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
        return openParams.TryGetValue(name, out var param) ? param : null;
    }

    /// <summary>
    /// Grid 上的自訂按鈕欄位：執行SQL、開啟畫面用那一列的值（@欄位 那一列沒有的再取畫面上的欄位、目前這筆、開啟時的傳入參數），
    /// SQL 執行成功後 reload 重新讀取；其他動作照畫面上的按鈕執行
    /// </summary>
    private void RunRowButton(GridColumnDefinition c, DataRow row, Action reload)
    {
        var b = c.Button;
        if (c.IsLink && (mode != Mode.Browse || pickMode)) return;    // 「點擊開啟」：輸入中點格子是要輸入；選取視窗點一下是選取
        if (mode != Mode.Browse)
        {
            MessageBox.Show("輸入中不能按清單上的按鈕，請先按「確定」或「取消」。", "提醒");
            return;
        }
        if (b != null && !ButtonRunner.CheckAllowed(b, perm)) return;
        if (b != null && (b.Action == ButtonAction.執行SQL || !string.IsNullOrWhiteSpace(b.PreActionSql)) && !canRunSql)
        {
            MessageBox.Show($"你沒有這個畫面的編修權限，不能執行按鈕「{b.Text}」。", "提醒");
            return;
        }
        object Other(string name)
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            return openParams.TryGetValue(name, out var v) ? v : null;
        }
        IReadOnlyDictionary<string, object> result = null;
        bool? done = ButtonRunner.RunRowButton(b, row, Other, def.SourcePath, this, def.ConnectionString, def.FormKey, values => result = values);
        if (done == null)
        {
            RunButton(b);
            return;
        }
        if (done == true) reload();
        if (result != null) ButtonRunner.FillFields(result, inputs, reportMissing: !string.IsNullOrWhiteSpace(b.SqlReturn));
    }

    /// <summary>
    /// 按鈕的「執行前檢查」：選取的資料每一筆都要符合條件才執行；沒有選取、不符合、條件寫錯時提醒並回傳 false
    /// </summary>
    private bool PassesPreCheck(ButtonDefinition b)
    {
        if (string.IsNullOrWhiteSpace(b.PreCheck)) return true;
        var (rows, labelOf) = SelectedDataRows();
        return ButtonRunner.PassesPreCheck(b, rows, labelOf, "請先在清單選取要處理的資料。");
    }

    /// <summary>
    /// 按鈕要處理的資料列：單頭清單選取的列（沒有清單時是目前這筆）；只放 SQL 清單的畫面是正在操作的清單上選取的列。
    /// labelOf 是提醒訊息裡用來指出那一筆的文字（主鍵，沒有主鍵用第一個顯示的欄位）
    /// </summary>
    private (List<DataRow> Rows, Func<DataRow, string> LabelOf) SelectedDataRows()
    {
        if (HasMasterTable)
        {
            var indexes = listGrid != null ? SelectedRowIndexes() : HasCurrent ? new List<int> { current } : new List<int>();
            var keys = def.MasterKeys.Select(k => k.Column).Where(results.Columns.Contains).ToList();
            return (indexes.Select(i => results.Rows[i]).ToList(),
                    r => keys.Count > 0 ? string.Join("/", keys.Select(k => Convert.ToString(r[k]))) : Convert.ToString(r[0]));
        }
        var grid = sqlGrids.Select(x => x.Grid).OrderByDescending(g => g.ContainsFocus).FirstOrDefault(g => g.SelectedCells.Count > 0);
        if (grid == null) return (new List<DataRow>(), null);
        var rows = grid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.OwningRow).Distinct().OrderBy(r => r.Index)
                       .Select(r => (r.DataBoundItem as DataRowView)?.Row).Where(r => r != null).ToList();
        string first = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).OrderBy(c => c.DisplayIndex)
                           .Select(c => c.DataPropertyName).FirstOrDefault(n => !string.IsNullOrEmpty(n));
        return (rows, r => first != null && r.Table.Columns.Contains(first) ? Convert.ToString(r[first]) : Convert.ToString(r[0]));
    }

    /// <summary>SQL 的 @參數有沒有用到畫面上的欄位（計算欄位不算）；沒有 = 不用先輸入條件</summary>
    private bool UsesScreenFields(string sql) =>
        !string.IsNullOrWhiteSpace(sql)
        && ButtonRunner.ParameterNames(sql).Any(n => def.Fields.Any(f => !f.IsCalculated && f.Column.Equals(n, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// 執行按鈕設定的 SQL。@欄位名稱 帶入目前這筆的值：
    /// 先找查詢結果裡的欄位，沒有就找畫面上的輸入欄位；都沒有就是 NULL
    /// </summary>
    private void RunCustomSql(ButtonDefinition b) => RunSqlOnSelection(b, b.Sql, quiet: false);

    /// <summary>
    /// 執行SQL 的 SQL 沒有用到任何 @參數（例如直接 INSERT 一筆）：跟目前這筆無關，清單是空的、還沒查詢時也能在瀏覽中按
    /// </summary>
    private bool StandaloneSql(ButtonDefinition b) =>
        ActionOf(b) == ButtonAction.執行SQL && canRunSql && HasMasterTable
        && !string.IsNullOrWhiteSpace(b.Sql) && !ButtonRunner.ParameterNames(b.Sql).Any();

    /// <summary>true = 存檔時不跳「新增完成」「修改完成」（按鈕「先存檔再執行」：執行完只跳一次「執行完成」）</summary>
    private bool quietSave;

    /// <summary>
    /// 按鈕「先存檔再執行」：新增、修改中先照「確定」存檔，存好回到瀏覽才回傳 true（接著對這筆執行 SQL、重讀）。
    /// 存檔失敗（必填沒填等）留在輸入狀態；單頭存好但進入單身時提醒還沒執行
    /// </summary>
    private bool SaveBeforeRun(ButtonDefinition b)
    {
        var before = mode;
        quietSave = true;
        try
        {
            Accept();
        }
        finally
        {
            quietSave = false;
        }
        if (mode == Mode.Browse && HasCurrent) return true;
        if (mode != before)
            MessageBox.Show($"已經存檔，但「{b.Text}」還沒執行；完成單身後再按一次「{b.Text}」。", "提醒");
        return false;
    }

    /// <summary>
    /// 對選取的資料執行 SQL（同一個交易，失敗全部還原）：清單選了多筆時每一筆各執行一次，沒選就用目前這筆；
    /// 只放 SQL 清單的畫面用 SQL 清單上選取的列。@欄位名稱 先找那一筆的欄位，沒有就找畫面上的輸入欄位、開啟時的傳入參數。
    /// quiet = 成功時不顯示「執行完成」（按鈕的「執行後動作」）；onResult = SQL 查出來的第一筆另外交給呼叫端（開啟畫面的傳入參數用）；回傳是否成功
    /// </summary>
    private bool RunSqlOnSelection(ButtonDefinition b, string sql, bool quiet, Action<IReadOnlyDictionary<string, object>> onResult = null)
    {
        object Other(string name)
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            return openParams.TryGetValue(name, out var param) ? param : null;    // 別的畫面開啟時傳進來的參數
        }
        Func<string, object> ValueOf(DataRow row) => name => row != null && row.Table.Columns.Contains(name) ? row[name] : Other(name);

        // 新增、修改中：只執行一次，@欄位名稱 先取畫面上正在輸入的值；執行完不重讀資料，才不會蓋掉正在輸入的內容
        bool editing = mode is Mode.Insert or Mode.Modify;
        // SQL 清單上自訂勾選框有打勾的列：只對打勾的列執行（每列各一次），執行完重查清單
        var checkedSqlRows = editing ? new List<DataRow>() : sqlGrids.Select(x => GridCells.CheckedRows(x.Grid)).FirstOrDefault(r => r.Count > 0) ?? new List<DataRow>();
        // 單頭清單有自訂勾選框且有打勾：用打勾的列，沒有才用選取的列
        var ticked = editing || listGrid == null ? new List<int>()
                   : GridCells.CheckedRows(listGrid).Select(r => results.Rows.IndexOf(r)).Where(i => i >= 0).OrderBy(i => i).ToList();
        var indexes = editing || checkedSqlRows.Count > 0 ? new List<int>() : ticked.Count > 0 ? ticked : SelectedRowIndexes();
        if (!editing && checkedSqlRows.Count == 0 && indexes.Count == 0 && HasCurrent) indexes.Add(current);
        var rows = editing ? new List<DataRow>() : checkedSqlRows.Count > 0 ? checkedSqlRows
                 : HasMasterTable ? indexes.Select(i => results.Rows[i]).ToList() : SelectedDataRows().Rows;
        Func<string, object> editingValue = name =>
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            if (mode == Mode.Modify && HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            return openParams.TryGetValue(name, out var param) ? param : null;
        };
        var valueOfs = editing ? new List<Func<string, object>> { editingValue }
                     : rows.Count > 0 ? rows.Select(ValueOf).ToList() : new List<Func<string, object>> { ValueOf(null) };
        IReadOnlyDictionary<string, object> result = null;
        bool ok = ButtonRunner.RunSql(b, def.ConnectionString, valueOfs, def.FormKey, sql, quiet, values => result = values);
        // 資料可能被 SQL 改過，重讀執行過的那幾筆（瀏覽時）
        if (ok && !editing && HasMasterTable && HasKey && indexes.Count > 0)
        {
            RefreshRows(indexes);
            if (HasCurrent) ShowCurrent();                 // 畫面上的欄位也換成重讀後的值（例如生效後的核准人、核准日）
            SetMode(mode);
        }
        else if (ok && !editing && HasMasterTable && !HasKey && indexes.Count > 0 && lastQuery != null)
        {
            // 沒有主鍵、沒辦法只重讀那幾筆：整個重新查詢，停回原本那一筆
            int keep = current;
            RefreshResults(null);
            if (results.Rows.Count > 0) MoveTo(Math.Min(Math.Max(keep, 0), results.Rows.Count - 1));
        }
        else if (ok && !editing && HasMasterTable && rows.Count == 0 && checkedSqlRows.Count == 0)
        {
            // 沒有對任何一筆執行（例如清單還是空的，SQL 直接 INSERT 一筆）：重新查詢，才看得到新的資料
            if (lastQuery != null) RefreshResults(null);
            else RunQuery();
        }
        else if (ok && (!HasMasterTable || checkedSqlRows.Count > 0)) LoadSqlLists();   // SQL 清單的資料可能被 SQL 改過（打勾也一併清掉），重查清單
        // SQL 查出來的值（「SQL 回傳對應」）等重讀完再填進畫面上的欄位，才不會被重讀蓋掉
        if (result != null) ButtonRunner.FillFields(result, inputs, reportMissing: !string.IsNullOrWhiteSpace(b.SqlReturn) && onResult == null);
        if (result != null) onResult?.Invoke(result);
        return ok;
    }

    /// <summary>列印報表：印目前這筆；清單選了多筆時每筆一頁</summary>
    private void PrintReport(ButtonDefinition b)
    {
        var rows = SelectedRowIndexes();
        if (rows.Count == 0 && HasCurrent) rows.Add(current);
        // 「瀏覽時可輸入（列印用）」的欄位：印畫面上輸入的值（不是資料庫裡的）
        var screen = def.Fields.Where(f => f.BrowseInput && !f.IsTextLabel && inputs.ContainsKey(f)).ToList();
        var records = rows.Select(r => (Func<string, object>)(name =>
            screen.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } typed ? GetValue(typed)
            : results.Columns.Contains(name) ? results.Rows[r][name]
            : def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } field ? GetValue(field) : null)).ToList();
        ButtonRunner.Print(b, def.SourcePath, def.ConnectionString, records, this, screenValues: screen.Select(f => f.Column).ToList());
    }

    /// <summary>
    /// SQL 清單的「雙擊開啟畫面」：雙擊一列開啟設定的畫面，傳入參數的 @名稱 先取那一列的值，再找畫面上的欄位、目前這筆、開啟時的傳入參數。
    /// 選取視窗裡雙擊是選取帶回（見 SetupPickMode）
    /// </summary>
    private void HookSqlListOpen(GridDefinition g, DataGridView grid)
    {
        var button = ButtonRunner.ListOpenButton(g);
        bool editable = g.HasEditLayout;                  // 設計過編輯視窗版面：雙擊開編輯視窗（優先於雙擊開啟畫面的預設畫面）
        bool hasCases = ButtonRunner.ParseFormCases(g.OpenFormCases).Any();
        if (button == null && !editable) return;
        grid.CellDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0 || pickMode) return;                  // 選取視窗：雙擊是選取帶回（SetupPickMode）
            if (GridCells.LinkOf(grid, e.ColumnIndex) != null) return;   // 「點擊開啟」的欄位點一下就開了
            if (grid.Rows[e.RowIndex].DataBoundItem is not DataRowView view) return;
            var row = view.Row;
            object ValueOf(string name)
            {
                if (row.Table.Columns.Contains(name)) return row[name];
                var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (field != null) return GetValue(field);
                if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
                return openParams.TryGetValue(name, out var v) ? v : null;
            }
            // 有編輯視窗版面：只有這一列符合「依條件開啟」的某個條件才開別的畫面（預設的畫面定義檔不算），否則開自己的編輯視窗
            bool openOther = button != null && (!editable || hasCases && ButtonRunner.HasTarget(new ButtonDefinition { TargetFormCases = g.OpenFormCases }, ValueOf));
            if (!openOther)
            {
                EditSqlListRow(g, row);
                return;
            }
            ButtonRunner.OpenForm(button, def.SourcePath, this, ValueOf, onSaved: _ => LoadSqlLists(), connectionString: def.ConnectionString);
        };
    }

    /// <summary>「在清單上直接修改」可以改的欄位：存回資料表裡有、不是主鍵對應、不是自動編號的欄位（讀資料表結構一次後記住）</summary>
    private readonly Dictionary<GridDefinition, (string FullTable, string Table, List<GridColumnDefinition> Columns)> inlineTables = new();

    private (string FullTable, string Table, List<GridColumnDefinition> Columns) InlineTable(GridDefinition g)
    {
        if (inlineTables.TryGetValue(g, out var info)) return info;
        var (schema, table) = SqlListEdit.ResolveTable(def.ConnectionString, g.EditTable);
        info = (Dialect.Table(schema, table), table, SqlListEdit.Columns(def.ConnectionString, schema, table));
        inlineTables[g] = info;
        return info;
    }

    private HashSet<string> InlineEditColumns(GridDefinition g)
    {
        try
        {
            var (_, _, columns) = InlineTable(g);
            var keyTables = GridDefinition.ParseLinks(g.EditKeyText ?? "").Select(p => p.Detail)
                .Concat(columns.Where(c => c.IsKey).Select(c => c.Column)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // 有設「可修改的欄位」就只開放那幾個
            var only = (g.InlineEditColumns ?? "").Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                  .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return columns.Where(c => !c.NoEntry && !c.IsIdentity && !keyTables.Contains(c.Column) && (only.Count == 0 || only.Contains(c.Column)))
                          .Select(c => c.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"SQL 清單「{g.Title}」不能直接修改：{ex.Message}", "提醒");
            return new HashSet<string>();
        }
    }

    /// <summary>
    /// 單頭清單設了「存回資料表」：清單 SQL 帶出來（單頭資料表沒有）的欄位，那張表有同名欄位的，編輯視窗可以修改，
    /// 按「確定」時跟單頭一起存回那張表（用「主鍵對應」找那一筆，沒有就新增）。
    /// 回傳 null = 沒設定；讀資料表結構一次後記住
    /// </summary>
    private (string FullTable, string Table, List<(string List, string Table)> Keys, Dictionary<string, GridColumnDefinition> Columns)? extraSave;
    private bool extraSaveLoaded;

    private (string FullTable, string Table, List<(string List, string Table)> Keys, Dictionary<string, GridColumnDefinition> Columns)? ExtraSave()
    {
        if (extraSaveLoaded) return extraSave;
        extraSaveLoaded = true;
        if (listDef is not { IsMasterList: true } || string.IsNullOrWhiteSpace(listDef.EditTable)) return null;
        try
        {
            var (schema, table) = SqlListEdit.ResolveTable(def.ConnectionString, listDef.EditTable);
            var columns = SqlListEdit.Columns(def.ConnectionString, schema, table);
            // 主鍵對應：「清單欄位=資料表欄位」；空白 = 那張表的主鍵，清單上要有同名欄位
            var pairs = GridDefinition.ParseLinks(listDef.EditKeyText ?? "");
            List<(string List, string Table)> keys = pairs.Count > 0
                ? pairs.Select(p => (p.Master, p.Detail)).ToList()
                : columns.Where(c => c.IsKey).Select(c => (c.Column, c.Column)).ToList();
            if (keys.Count == 0) throw new InvalidOperationException($"「{table}」沒有主鍵，請在單頭清單的「主鍵對應」設定「清單欄位=資料表欄位」，例如 專案序號=專案序號。");
            var keyColumns = keys.Select(k => k.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var byName = columns.Where(c => !c.NoEntry && !keyColumns.Contains(c.Column)).ToDictionary(c => c.Column, StringComparer.OrdinalIgnoreCase);
            // 只開放清單 SQL 帶出來的欄位（單頭資料表本身的欄位照舊存單頭）
            var editable = listDef.Columns.Where(c => c.FromListSql && byName.ContainsKey(c.Column))
                                          .ToDictionary(c => c.Column, c => byName[c.Column], StringComparer.OrdinalIgnoreCase);
            extraSave = (Dialect.Table(schema, table), table, keys, editable);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"單頭清單的「存回資料表」設定有問題，清單 SQL 帶出來的欄位只能顯示：{ex.Message}", "提醒");
        }
        return extraSave;
    }

    /// <summary>從要存的值裡分出「存回資料表」的欄位（values 會移除那些欄位）</summary>
    private Dictionary<string, object> SplitExtraValues(Dictionary<string, object> values)
    {
        var extra = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (ExtraSave() is not { } info) return extra;
        foreach (var key in values.Keys.Where(info.Columns.ContainsKey).ToList())
        {
            extra[key] = values[key];
            values.Remove(key);
        }
        return extra;
    }

    /// <summary>
    /// 把「存回資料表」的欄位存回去：用主鍵對應（值取清單這一列）UPDATE，找不到那一筆就新增（全部都沒填時不新增）。
    /// 成功後把值寫回查詢結果這一列（重讀單頭不會讀這些欄位）
    /// </summary>
    private void SaveExtraValues(System.Data.Common.DbConnection conn, System.Data.Common.DbTransaction tran, DataRow row, Dictionary<string, object> extra)
    {
        if (extra.Count == 0 || row == null || ExtraSave() is not { } info) return;
        var d = Dialect;
        var missing = info.Keys.Where(k => !row.Table.Columns.Contains(k.List)).Select(k => k.List).ToList();
        if (missing.Count > 0) throw new InvalidOperationException("「主鍵對應」的清單欄位，清單查詢結果裡沒有：" + string.Join("、", missing));
        var list = extra.ToList();
        using (var cmd = d.CreateCommand(conn))
        {
            cmd.Transaction = tran;
            for (int i = 0; i < list.Count; i++) d.AddParam(cmd, $"v{i}", list[i].Value ?? DBNull.Value);
            cmd.CommandText = $"UPDATE {info.FullTable} SET {string.Join(", ", list.Select((v, i) => $"{d.Quote(v.Key)} = {d.Param($"v{i}")}"))} WHERE "
                            + SqlListEdit.Where(d, cmd, info.Keys, row);
            int n = cmd.ExecuteNonQuery();
            if (n > 1) throw new InvalidOperationException($"「主鍵對應」在「{info.Table}」對到 {n} 筆，請檢查單頭清單的「主鍵對應」。");
            if (n == 0 && list.Any(v => v.Value is not null and not DBNull && !(v.Value is string s && s.Trim() == "")))
            {
                cmd.Parameters.Clear();
                var names = new List<string>();
                var values = new List<string>();
                for (int i = 0; i < info.Keys.Count; i++)
                {
                    d.AddParam(cmd, $"k{i}", row[info.Keys[i].List]);
                    names.Add(d.Quote(info.Keys[i].Table));
                    values.Add(d.Param($"k{i}"));
                }
                for (int i = 0; i < list.Count; i++)
                {
                    d.AddParam(cmd, $"v{i}", list[i].Value ?? DBNull.Value);
                    names.Add(d.Quote(list[i].Key));
                    values.Add(d.Param($"v{i}"));
                }
                cmd.CommandText = $"INSERT INTO {info.FullTable} ({string.Join(", ", names)}) VALUES ({string.Join(", ", values)})";
                cmd.ExecuteNonQuery();
            }
        }
        Audit.Write(def.FormKey, info.Table, "修改", Audit.KeyText(info.Keys.Select(k => new KeyValuePair<string, object>(k.Table, row[k.List]))),
                    extra.ToDictionary(v => v.Key, v => Audit.Format(v.Value)));
    }

    /// <summary>存好後把「存回資料表」的值寫進查詢結果這一列（清單、編輯視窗顯示新的值）</summary>
    private static void ApplyExtraValues(DataRow row, Dictionary<string, object> extra)
    {
        if (row == null) return;
        foreach (var (column, value) in extra)
        {
            if (!row.Table.Columns.Contains(column)) continue;
            try { row[column] = value ?? DBNull.Value; }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException)
            {
                row[WidenColumn(row.Table.Columns[column])] = value ?? DBNull.Value;
            }
        }
        if (row.RowState == DataRowState.Modified) row.AcceptChanges();
    }

    /// <summary>
    /// 把 SQL 清單上直接改過的列存回「存回資料表」（同一個交易，失敗全部還原）；回傳存了幾筆，失敗回傳 -1
    /// </summary>
    private int SaveInlineSqlEdits()
    {
        var work = new List<(GridDefinition Def, DataTable Table, List<DataRow> Rows)>();
        foreach (var (g, grid) in sqlGrids.Where(x => x.Def.IsInlineEditSqlList))
        {
            grid.EndEdit();
            if (grid.BindingContext?[grid.DataSource] is CurrencyManager cm) cm.EndCurrentEdit();
            if (grid.DataSource is not DataTable t) continue;
            var rows = t.Rows.Cast<DataRow>().Where(r => r.RowState == DataRowState.Modified).ToList();
            if (rows.Count > 0) work.Add((g, t, rows));
        }
        if (work.Count == 0) return 0;
        var d = Dialect;
        int count = 0;
        try
        {
            using var conn = d.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();
            foreach (var (g, t, rows) in work)
            {
                var (fullTable, table, columns) = InlineTable(g);
                var keys = SqlListEdit.Keys(g.EditKeyText, columns, t);
                var editable = InlineEditColumns(g);
                foreach (var row in rows)
                {
                    var changed = t.Columns.Cast<DataColumn>().Where(c => editable.Contains(c.ColumnName)
                        && !Equals(row[c, DataRowVersion.Original], row[c, DataRowVersion.Current])).ToList();
                    if (changed.Count == 0) continue;
                    using var cmd = d.CreateCommand(conn);
                    cmd.Transaction = tran;
                    var sets = new List<string>();
                    foreach (var c in changed)
                    {
                        d.AddParam(cmd, $"v{sets.Count}", row[c] ?? DBNull.Value);
                        sets.Add($"{d.Quote(c.ColumnName)} = {d.Param($"v{sets.Count}")}");
                    }
                    cmd.CommandText = $"UPDATE {fullTable} SET {string.Join(", ", sets)} WHERE " + SqlListEdit.Where(d, cmd, keys, row);
                    int n = cmd.ExecuteNonQuery();
                    if (n == 0) throw new InvalidOperationException($"在「{table}」找不到要修改的那一筆（可能已被其他人刪除，或主鍵對應不對）。");
                    if (n > 1) throw new InvalidOperationException($"「主鍵對應」在「{table}」對到 {n} 筆，沒有存檔，請檢查 SQL 清單的「主鍵對應」。");
                    count++;
                    Audit.Write(def.FormKey, table, "修改", Audit.KeyText(keys.Select(k => new KeyValuePair<string, object>(k.Table, row[k.List]))), g.Title);
                }
            }
            tran.Commit();
            return count;
        }
        catch (Exception ex)
        {
            MessageBox.Show("存檔失敗，清單上的修改都沒有存：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return -1;
        }
    }

    /// <summary>
    /// SQL 清單的編輯視窗（照 SQL 清單設定的「編輯視窗版面」）：欄位值取雙擊那一列。
    /// 有設「存回資料表」時，資料表裡有同名欄位的可以修改，按「確定」用主鍵對應 UPDATE 那張表；沒設時欄位只顯示，靠版面上的按鈕（執行SQL）改資料。
    /// 關閉後重查 SQL 清單
    /// </summary>
    private void EditSqlListRow(GridDefinition g, DataRow listRow)
    {
        try
        {
            var d = Dialect;
            string fullTable = null, table = null;
            List<(string List, string Table)> keys = null;
            var tableColumns = new Dictionary<string, GridColumnDefinition>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(g.EditTable))
            {
                string schema;
                (schema, table) = SqlListEdit.ResolveTable(def.ConnectionString, g.EditTable);
                fullTable = d.Table(schema, table);
                var columns = SqlListEdit.Columns(def.ConnectionString, schema, table);
                keys = SqlListEdit.Keys(g.EditKeyText, columns, listRow.Table);
                var keyColumns = keys.Select(k => k.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var c in columns.Where(c => !c.NoEntry && !keyColumns.Contains(c.Column))) tableColumns[c.Column] = c;
            }
            // 資料表有同名欄位（而且有修改權限）的可以改，型別、長度、必填照資料表；其他只顯示
            var fields = g.EditColumns.Select(c =>
            {
                if (!perm.Modify || !tableColumns.TryGetValue(c.Column, out var t)) return InputHelper.FromGridColumn(c, true);   // 畫面欄位照樣可以輸入
                var f = InputHelper.FromGridColumn(c, false);
                f.DataType = t.DataType;
                f.MaxLength = t.MaxLength;
                f.IsNullable = t.IsNullable;
                return f;
            }).ToList();
            using var dlg = new RecordEditDialog(g.Title ?? "SQL 清單", fields, col => listRow.Table.Columns.Contains(col) ? listRow[col] : null,
                                                 g.EditFormSize, def.ConnectionString, g.EditButtons, def.SourcePath, g.EditLists,
                                                 g.EditBackColor, g.EditFont(body.Font), perm);
            bool ok = dlg.ShowDialog(this) == DialogResult.OK;
            if (ok && fullTable != null && dlg.Values.Count > 0)
            {
                using var conn = d.Open(def.ConnectionString);
                using var cmd = d.CreateCommand(conn);
                var sets = new List<string>();
                foreach (var (column, value) in dlg.Values)
                {
                    d.AddParam(cmd, $"v{sets.Count}", value);
                    sets.Add($"{d.Quote(column)} = {d.Param($"v{sets.Count}")}");
                }
                cmd.CommandText = $"UPDATE {fullTable} SET {string.Join(", ", sets)} WHERE " + SqlListEdit.Where(d, cmd, keys, listRow);
                int rows = cmd.ExecuteNonQuery();
                if (rows == 0) MessageBox.Show($"在「{table}」找不到這一筆，沒有更新到資料（可能已被其他人刪除，或主鍵對應不對）。", "提醒");
                else if (rows > 1) MessageBox.Show($"「主鍵對應」在「{table}」對到 {rows} 筆，這幾筆都改了，請檢查主鍵對應。", "提醒");
                Audit.Write(def.FormKey, table, "修改", Audit.KeyText(keys.Select(k => new KeyValuePair<string, object>(k.Table, listRow[k.List]))), g.Title);
            }
            LoadSqlLists();                                // 存檔、或版面上的按鈕改了資料：清單顯示最新的
        }
        catch (Exception ex)
        {
            MessageBox.Show("修改資料失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// 開啟畫面：傳入參數的 @欄位 先找「執行後動作」SQL 查出來的值（例如剛轉出的出貨單號），再找畫面上的輸入欄位、目前這筆；
    /// 選取視窗帶回的值填進欄位（欄位的開窗選取也用這個）
    /// </summary>
    private void OpenOtherForm(ButtonDefinition b, IReadOnlyDictionary<string, object> preResult = null) =>
        ButtonRunner.OpenForm(b, def.SourcePath, this, name =>
        {
            if (ButtonRunner.TryGetResult(preResult, name, out var fromSql)) return fromSql;
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null && mode != Mode.Browse) return GetValue(field);
            if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            // 只放 SQL 清單的畫面：帶 SQL 清單上選取的那一列
            if (!HasMasterTable && SelectedDataRows().Rows.FirstOrDefault() is { } row && row.Table.Columns.Contains(name)) return row[name];
            return field != null ? GetValue(field) : null;
        }, values => ButtonRunner.FillFields(values, inputs), RefreshResults,     // 「存檔後關閉並重新整理」：開啟的畫面存檔後重新查詢
           def.ConnectionString,                                                  // 傳入參數的 SQL 運算式用這個畫面的資料庫計算
           rows => AddReturnedRows(b, rows));

    /// <summary>「帶回到 Grid」：選取視窗選的資料新增到那個單身（單身要在可以輸入的狀態）</summary>
    private void AddReturnedRows(ButtonDefinition b, IReadOnlyList<IReadOnlyDictionary<string, object>> rows)
    {
        var part = details.FirstOrDefault(p => p.Def.TableName.Equals(b.ReturnGrid.Trim(), StringComparison.OrdinalIgnoreCase));
        if (part == null)
            MessageBox.Show($"這個畫面沒有單身「{b.ReturnGrid}」，請到畫面設計檢查按鈕「{b.Text}」的「帶回到 Grid」。", "提醒");
        else if (part.Grid.ReadOnly)
            MessageBox.Show("請先按「新增」、「修改」或「單身」，單身可以輸入時再帶回。", "提醒");
        else
            ButtonRunner.AddGridRows(part.Grid, rows);
    }

    /// <summary>
    /// 單頭要查的欄位：畫面欄位，加上單身關聯、單頭清單會用到但沒放在畫面上的單頭欄位。
    /// 單頭資料表固定用別名 T0；單頭 JOIN 帶進來的欄位用「關聯資料表別名.原始欄位 AS 欄位名稱」
    /// </summary>
    /// <param name="fromListSql">清單查詢的資料來自清單 SQL（別名 T0）：欄位直接取 T0 的同名欄位，清單 SQL 帶出來的欄位也查；清單 SQL 沒帶出來的 JOIN 欄位照樣從 JOIN 取</param>
    private string SelectColumns(ISet<string> skipJoins = null, bool fromListSql = false)
    {
        var joins = def.Joins.Select(j => j.Alias).Where(a => skipJoins == null || !skipJoins.Contains(a)).ToHashSet();
        var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string alias, string source)
        {
            if (string.IsNullOrEmpty(alias) || fromListSql && ListSqlProvides(name)) columns.TryAdd(name, GridSql.Base(Dialect, name));
            else if (joins.Contains(alias)) columns.TryAdd(name, $"{GridSql.Joined(Dialect, alias, source)} AS {Dialect.Quote(name)}");
        }
        foreach (var f in def.Fields.Where(f => !f.IsCalculated)) Add(f.Column, f.JoinAlias, f.SourceColumn);
        foreach (var master in details.SelectMany(p => p.Def.Links).Select(l => l.Master))
            if (!columns.ContainsKey(master)) Add(master, null, null);
        foreach (var c in listDef?.Columns ?? new List<GridColumnDefinition>())
            if (!c.ScreenOnly && (fromListSql || !c.FromListSql) && (fromListSql || !c.IsJoin || joins.Contains(c.JoinAlias))) Add(c.Column, c.JoinAlias, c.SourceColumn);
        return string.Join(", ", columns.Values);
    }

    /// <summary>
    /// 清單 SQL 會不會帶出這個欄位：看最外層 SELECT 帶出來的名稱（有 AS 看別名，例如 d.包裝單號 AS 專案序號 只帶出 專案序號）；
    /// 只出現在 ON、WHERE、ORDER BY 的不算（例如 ON T0.品項編號 = m.產品編號 不會讓外層去取 T0.產品編號）；
    /// SELECT * 時看不出來，照舊看欄位清單有沒有寫到這個名稱
    /// </summary>
    private bool ListSqlProvides(string column) =>
        !string.IsNullOrWhiteSpace(listDef?.ListSql)
        && (SqlList.OutputColumns(listDef.ListSql) is { } output
            ? output.Contains(column)                       // 看帶出來的名稱：d.包裝單號 AS 專案序號 帶出的是 專案序號，不是 包裝單號
            : System.Text.RegularExpressions.Regex.IsMatch(SqlList.SelectList(listDef.ListSql), $@"(?<![\p{{L}}\p{{N}}_]){System.Text.RegularExpressions.Regex.Escape(column)}(?![\p{{L}}\p{{N}}_])",
                                                        System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    /// <summary>JOIN 欄位清單 SQL 沒帶出來的 JOIN（清單 SQL 寫好之後才 JOIN 的）：外層要自己 JOIN</summary>
    private HashSet<string> ListSqlMissingJoins() =>
        def.Fields.Where(f => f.IsJoin && !f.IsCalculated).Select(f => (f.Column, f.JoinAlias))
            .Concat((listDef?.Columns ?? new List<GridColumnDefinition>()).Where(c => c.IsJoin && !c.ScreenOnly).Select(c => (c.Column, c.JoinAlias)))
            .Where(x => !ListSqlProvides(x.Column)).Select(x => x.JoinAlias).ToHashSet();

    /// <summary>
    /// 單頭的 FROM：單頭資料表（別名 T0），有單頭 JOIN 欄位時 LEFT JOIN 關聯資料表；skipJoins 的 JOIN 不加；
    /// baseTable = 換掉單頭資料表（清單 SQL 的子查詢）
    /// </summary>
    private string MasterFrom(ISet<string> skipJoins = null, string baseTable = null) =>
        GridSql.From(Dialect, baseTable ?? def.FullTableName, def.Joins,
                     def.Fields.Select(f => f.JoinAlias).Concat(listDef?.Columns.Select(c => c.JoinAlias) ?? Enumerable.Empty<string>())
                        .Where(a => !string.IsNullOrEmpty(a) && (skipJoins == null || !skipJoins.Contains(a))));

    /// <summary>
    /// 只有單頭清單裡沒勾顯示的欄位用到的 JOIN（通常是給編輯視窗用的）：清單查詢時可以不 JOIN。
    /// 單頭欄位、清單顯示的欄位、單身關聯用到的不算；沒有主鍵時不省（補讀要用主鍵）
    /// </summary>
    private HashSet<string> ListOnlyJoins()
    {
        if (listDef == null || !HasKey) return new HashSet<string>();
        var masters = details.SelectMany(p => p.Def.Links).Select(l => l.Master).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needed = def.Fields.Select(f => f.JoinAlias)
            .Concat(listDef.Columns.Where(c => c.IsJoin && (c.Visible || masters.Contains(c.Column)
                                                            || def.Fields.Any(f => f.Column.Equals(c.Column, StringComparison.OrdinalIgnoreCase))))
                                   .Select(c => c.JoinAlias))
            .Where(a => !string.IsNullOrEmpty(a)).ToHashSet();
        return listDef.Columns.Where(c => c.IsJoin && !needed.Contains(c.JoinAlias)).Select(c => c.JoinAlias).ToHashSet();
    }

    /// <summary>清單查詢時沒讀完整的列：用主鍵補讀沒查的欄位（編輯視窗要顯示這一筆之前呼叫）</summary>
    private DataRow EnsureFullRow(DataRow row)
    {
        if (row == null || partialRows == null || !partialRows.Remove(row) || row.RowState is DataRowState.Detached or DataRowState.Deleted) return row;
        try
        {
            DataRow fresh = LoadRowByKey(def.MasterKeys.ToDictionary(k => k.Column, k => row[k.Column]), row);
            if (fresh == null) return row;
            bool unchanged = row.RowState == DataRowState.Unchanged;
            CopyFreshValues(row, fresh);
            if (unchanged) row.AcceptChanges();
        }
        catch (Exception ex)
        {
            MessageBox.Show("讀取資料失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        return row;
    }

    /// <summary>單頭欄位在 SELECT / WHERE 裡的寫法：本身的欄位加別名 T0，JOIN 欄位用關聯資料表的欄位</summary>
    private string MasterExpr(FieldDefinition f) =>
        f.IsJoin ? GridSql.Joined(Dialect, f.JoinAlias, f.SourceColumn) : GridSql.Base(Dialect, f.Column);

    // ================= 計算欄位：公式用到的欄位改了就重算 =================

    private bool recalculating;

    /// <summary>公式用到的欄位（輸入、帶出、查詢顯示）有變動時重算</summary>
    private void HookFormulas()
    {
        // 單身公式用到單頭畫面上的欄位：新增、修改時那個欄位改了，單身每一列重算
        var detailUsed = def.Grids.Where(g => !g.IsMasterList && !g.IsSqlList).SelectMany(g => g.Columns)
            .Where(c => c.HasFormula).SelectMany(c => SafeNames(c.Formula)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in def.Fields.Where(f => detailUsed.Contains(f.Column) && inputs.ContainsKey(f)))
        {
            EventHandler changed = (s, e) =>
            {
                if (mode is not (Mode.Insert or Mode.Modify)) return;
                foreach (var part in details) GridCells.RecalcRows(part.Table, part.Def.Columns, MasterValueOf);
            };
            inputs[f].TextChanged += changed;
            if (inputs[f] is DateTimePicker dtp) dtp.ValueChanged += changed;
            if (inputs[f] is CheckBox cb) cb.CheckedChanged += changed;
        }
        var used = def.Fields.Where(f => f.HasFormula)
            .SelectMany(f => DateFormula.IsDateField(f) ? DateFormula.Names(f.Formula) : SafeNames(f.Formula)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (used.Count == 0) return;
        foreach (var f in def.Fields.Where(f => used.Contains(f.Column)))
        {
            EventHandler changed = (s, e) => RecalcFormulas();
            inputs[f].TextChanged += changed;
            if (inputs[f] is DateTimePicker dtp) dtp.ValueChanged += changed;
            if (inputs[f] is CheckBox cb) cb.CheckedChanged += changed;
        }
    }

    private static List<string> SafeNames(string formula)
    {
        try { return Formula.Names(formula); }
        catch (FormatException) { return new List<string>(); }
    }

    /// <summary>
    /// 重算有公式的欄位：計算欄位每個模式都算（查詢時清空）；資料表欄位設了公式，只在新增、修改時算（瀏覽時顯示資料庫裡存的值）。
    /// 有單頭清單時欄位只當查詢條件，計算欄位也不算
    /// </summary>
    private void RecalcFormulas()
    {
        if (recalculating) return;
        recalculating = true;
        try
        {
            bool editing = mode is Mode.Insert or Mode.Modify;
            // 只放自建欄位、SQL 清單的畫面（沒有單頭）瀏覽時也算
            bool showing = editing || (mode == Mode.Browse && (HasCurrent && listGrid == null || !HasMasterTable));
            // 日期欄位的公式（日期選擇1 + 7、DATEADD(...)）先算，用到其他日期公式欄位時先算它
            var dates = new Dictionary<FieldDefinition, DateTime?>();
            DateTime? ComputeDate(FieldDefinition f, HashSet<FieldDefinition> visiting)
            {
                if (dates.TryGetValue(f, out var done)) return done;
                if (!visiting.Add(f)) throw new FormatException("日期公式循環參照");
                var result = DateFormula.Evaluate(f.Formula, name =>
                {
                    var source = def.Fields.FirstOrDefault(x => x.Column.Equals(name, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new FormatException($"公式裡的欄位「{name}」不在畫面上");
                    return DateFormula.IsDateField(source) && (source.IsCalculated || editing) ? ComputeDate(source, visiting) : GetValue(source);
                }, f.DateFormat);
                dates[f] = result;
                return result;
            }
            foreach (var f in def.Fields.Where(f => DateFormula.IsDateField(f) && (f.IsCalculated || editing)))
            {
                DateTime? value = null;
                try { value = showing ? ComputeDate(f, new HashSet<FieldDefinition>()) : null; }
                catch (FormatException) { }                      // 寫法不對、循環參照：維持空白
                if (value == null) SetValue(f, null);
                else DefaultValue.Apply(f, inputs[f], value.Value);      // 日期選擇直接設日期；文字欄位依日期格式
            }
            var cache = new Dictionary<FieldDefinition, decimal?>();
            // 數字公式先算，文字公式（& 串接）再用算好的值接起來
            foreach (var f in def.Fields.Where(f => f.HasFormula && !DateFormula.IsDateField(f) && (f.IsCalculated || editing)).OrderBy(f => Formula.IsText(f.Formula)))
            {
                int decimals = f.DataType is "int" or "bigint" or "smallint" or "tinyint" ? 0 : f.Decimals;
                if (Formula.IsText(f.Formula))
                {
                    SetValue(f, showing ? Formula.EvaluateText(f.Formula, name =>
                        def.Fields.FirstOrDefault(x => x.Column.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } source
                            ? GetValue(source) : throw new FormatException($"公式裡的欄位「{name}」不在畫面上"), decimals, GridAggregate) : null);
                    continue;
                }
                decimal? value = showing ? Compute(f, cache, new HashSet<FieldDefinition>()) : null;
                SetValue(f, value == null ? null : Formula.Display(value.Value, decimals));
            }
        }
        finally
        {
            recalculating = false;
        }
    }

    /// <summary>算一個有公式的欄位；用到其他有公式的欄位時先算它（循環參照 = 算不出來）</summary>
    private decimal? Compute(FieldDefinition f, Dictionary<FieldDefinition, decimal?> cache, HashSet<FieldDefinition> visiting)
    {
        if (cache.TryGetValue(f, out var done)) return done;
        if (!visiting.Add(f)) throw new FormatException("公式循環參照");
        decimal? result = Formula.Evaluate(f.Formula, name =>
        {
            var source = def.Fields.FirstOrDefault(x => x.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (source == null) throw new FormatException($"公式裡的欄位「{name}」不在畫面上");
            if (source.HasFormula && (source.IsCalculated || mode is Mode.Insert or Mode.Modify))
                return Compute(source, cache, visiting) ?? throw new FormatException("算不出來");
            return GetValue(source);
        }, GridAggregate);
        cache[f] = result;
        return result;
    }

    /// <summary>畫面欄位（計算欄位、文字標籤）的公式用 SUM / COUNT / AVG / MAX / MIN(欄位)：加總畫面上第一個有這個欄位的 Grid</summary>
    private decimal GridAggregate(string function, string column)
    {
        var grid = AllGrids().Select(x => x.Grid).FirstOrDefault(x => GridCells.HasColumn(x, column));
        if (grid == null) throw new FormatException($"畫面上的清單沒有「{column}」");
        return GridCells.Aggregate(grid, function, column);
    }

    // ================= 單頭 JOIN：關聯欄位改了，重新帶出 JOIN 欄位 =================

    /// <summary>新增、修改時改了關聯欄位（例如廠商編號），停一下再查，不要每打一個字就查一次</summary>
    private readonly System.Windows.Forms.Timer joinTimer = new() { Interval = 300 };
    private readonly HashSet<GridJoinDefinition> pendingJoins = new();

    /// <summary>單頭 JOIN 的關聯欄位（在畫面上的）有變動時，排程重新帶出那個 JOIN 的欄位</summary>
    private void HookJoinRefresh()
    {
        var usedJoins = def.Joins.Where(j => def.Fields.Any(f => f.JoinAlias == j.Alias)).ToList();
        if (usedJoins.Count == 0) return;
        joinTimer.Tick += (s, e) =>
        {
            joinTimer.Stop();
            RefreshJoinFields();
        };
        FormClosed += (s, e) => joinTimer.Dispose();
        foreach (var f in def.Fields.Where(f => !f.IsJoin))
        {
            var joins = usedJoins.Where(j => j.Links.Any(l => l.Master.Equals(f.Column, StringComparison.OrdinalIgnoreCase))).ToList();
            if (joins.Count == 0) continue;
            EventHandler changed = (s, e) => QueueJoinRefresh(joins);
            inputs[f].TextChanged += changed;            // 文字框、下拉選單；開窗選取帶回的值也會觸發
            if (inputs[f] is DateTimePicker dtp) dtp.ValueChanged += changed;
            if (inputs[f] is CheckBox cb) cb.CheckedChanged += changed;
        }
    }

    private void QueueJoinRefresh(IEnumerable<GridJoinDefinition> joins)
    {
        if (mode is not (Mode.Insert or Mode.Modify)) return;      // 瀏覽時的值是查詢帶出來的，查詢條件不用帶
        pendingJoins.UnionWith(joins.Where(j => def.Fields.Any(f => f.JoinAlias == j.Alias)));
        if (pendingJoins.Count == 0) return;
        joinTimer.Stop();
        joinTimer.Start();
    }

    /// <summary>
    /// 依關聯欄位目前的值重新帶出 JOIN 欄位；關聯欄位沒填或對不到資料 = JOIN 欄位空白。
    /// joins = null：排程中的 JOIN（新增、修改時才帶）；force = 瀏覽時也帶（查無資料時顯示傳入參數對應的資料）
    /// </summary>
    private void RefreshJoinFields(IEnumerable<GridJoinDefinition> joinsToRefresh = null, bool force = false)
    {
        var joins = (joinsToRefresh ?? pendingJoins).ToList();
        if (joinsToRefresh == null) pendingJoins.Clear();
        if (!force && mode is not (Mode.Insert or Mode.Modify)) return;
        var d = Dialect;
        foreach (var j in joins)
        {
            var fields = def.Fields.Where(f => f.JoinAlias == j.Alias).ToList();
            var links = j.Links;
            if (links.Count == 0 || fields.Count == 0) continue;
            try
            {
                var values = links.Select(l => MasterValue(l.Master)).ToList();
                DataRow row = null;
                if (values.All(v => v != null && v != DBNull.Value && !(v is string s && s.Trim() == "")))
                {
                    using var conn = d.Open(def.ConnectionString);
                    using var cmd = d.CreateCommand(conn);
                    for (int i = 0; i < links.Count; i++) d.AddParam(cmd, $"j{i}", values[i]);
                    cmd.CommandText = $"SELECT {d.Top(1)}{string.Join(", ", fields.Select(f => $"{GridSql.Joined(d, j.Alias, f.SourceColumn)} AS {d.Quote(f.Column)}"))} "
                                    + $"FROM {j.FullTableName(d)}{d.TableAlias(j.Alias)} WHERE "
                                    + string.Join(" AND ", links.Select((l, i) => $"{GridSql.Joined(d, j.Alias, l.Detail)} = {d.Param($"j{i}")}"))
                                    + d.Limit(1);
                    var table = d.Fill(cmd);
                    row = table.Rows.Count > 0 ? table.Rows[0] : null;
                }
                foreach (var f in fields) SetValue(f, row?[f.Column]);
            }
            catch (Exception)
            {
                // 帶不出來只是少了顯示，不影響存檔
            }
        }
    }

    /// <summary>單頭欄位目前的值：畫面上有這個欄位就用輸入的值（格式不對 = null），沒有就用目前這筆的值</summary>
    private object MasterValue(string column)
    {
        var field = def.Fields.FirstOrDefault(f => !f.IsJoin && f.Column.Equals(column, StringComparison.OrdinalIgnoreCase));
        if (field != null)
        {
            try { return GetValue(field); }
            catch (FormatException) { return null; }
        }
        return mode == Mode.Modify && HasCurrent && results.Columns.Contains(column) ? results.Rows[current][column] : null;
    }

    // ================= 新增、修改、刪除 =================

    private void InsertRecord()
    {
        var values = CollectValues();
        if (values == null) return;
        var pending = PendingDetail();                     // 跟單頭一起輸入的單身（單頭存檔後畫面會重讀，先留住）
        if (pending == null) return;
        if (!InsertValues(values.ToDictionary(v => v.Key.Column, v => v.Value), notify: pending.Count == 0)) return;
        if (pending.Count > 0) SaveInlineDetail(pending, "新增完成");
        else if (HasDetail && HasCurrent) BeginDetail();   // 像 4GL：單頭存好直接進單身
    }

    /// <summary>
    /// 新增、修改單頭時一起輸入的單身：有異動的單身（part、明細表）；沒有異動 = 空的清單；必填沒填時提醒並回傳 null
    /// </summary>
    private List<(DetailPart Part, DataTable Table)> PendingDetail()
    {
        var pending = new List<(DetailPart, DataTable)>();
        if (!InlineDetail) return pending;
        foreach (var part in details)
        {
            part.Grid.EndEdit();
            if (BindingContext[part.Table] is CurrencyManager cm) cm.EndCurrentEdit();
            DropBlankRows(part);
            var changed = part.Table.Rows.Cast<DataRow>().Where(r => r.RowState != DataRowState.Unchanged).ToList();
            if (changed.Count == 0) continue;
            if (!ValidateDetail(part, changed)) return null;
            pending.Add((part, part.Table));
        }
        return pending;
    }

    /// <summary>單頭存好後，把一起輸入的單身放回去（新增的列帶入單頭的關聯欄位值）再存單身；單身存失敗時進入單身輸入，修正後再按確定</summary>
    private void SaveInlineDetail(List<(DetailPart Part, DataTable Table)> pending, string doneMessage)
    {
        foreach (var (part, table) in pending)
        {
            if (HasCurrent)
                foreach (var r in table.Rows.Cast<DataRow>().Where(r => r.RowState == DataRowState.Added))
                    foreach (var (master, detail) in part.Def.Links)
                        if (table.Columns.Contains(detail) && results.Columns.Contains(master)) r[detail] = results.Rows[current][master];
            part.Table = table;
            part.Grid.DataSource = table;
        }
        if (!SaveDetail(doneMessage)) SetMode(Mode.Detail);
    }

    // ================= 建檔 / 修改 / 核准 人與日期 =================

    /// <summary>單頭資料表實際有的欄位（讀一次資料庫結構後快取）；讀不到時 = 空的（不自動填）</summary>
    private HashSet<string> tableColumns;

    private bool TableHas(string column)
    {
        if (tableColumns == null)
        {
            try
            {
                tableColumns = SchemaReader.GetColumns(def.ConnectionString, def.TableSchema, def.TableName)
                                           .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                tableColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        return tableColumns.Contains(column);
    }

    /// <summary>欄位自己有設「預設值」（新增）或「修改時的值」（修改）時，照那個設定，不自動蓋掉</summary>
    private bool HasOwnSetting(string column, bool update)
    {
        bool Match(string c) => column.Equals(c, StringComparison.OrdinalIgnoreCase);
        return def.Fields.Any(f => Match(f.Column) && !string.IsNullOrWhiteSpace(update ? f.UpdateValue : f.DefaultValue))
            || def.Grids.Where(g => g.IsMasterList).SelectMany(g => g.Columns)
                  .Any(c => Match(c.Column) && !string.IsNullOrWhiteSpace(update ? c.EditUpdateValue : c.EditDefaultValue));
    }

    /// <summary>
    /// 資料表有「人」「人日」這組欄位時（建檔 / 建檔日、修改 / 修改日），自動填入登入帳號與現在時間；
    /// 沒有這些欄位、或欄位自己有設預設值 / 修改時的值，就不動
    /// </summary>
    private void StampUser(Dictionary<string, object> values, string column, bool update)
    {
        string user = SysContext.User?.UserId ?? Environment.UserName;
        if (TableHas(column) && !HasOwnSetting(column, update)) values[column] = user;
        if (TableHas(column + "日") && !HasOwnSetting(column + "日", update)) values[column + "日"] = DateTime.Now;
    }

    /// <summary>新增一筆單頭（key = 欄位名稱）；成功後讀回這筆、加到查詢結果並設為目前這筆</summary>
    /// <param name="notify">false = 不跳「新增完成」（清單直接新增，新的那筆出現在清單上就知道了）</param>
    private bool InsertValues(Dictionary<string, object> values, bool notify = true)
    {
        values = new Dictionary<string, object>(values, StringComparer.OrdinalIgnoreCase);
        StampUser(values, "建檔", update: false);                // 有建檔、建檔日欄位就自動填登入帳號、現在時間
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var cmd = Dialect.CreateCommand(conn);
            var list = values.ToList();
            for (int i = 0; i < list.Count; i++)
                Dialect.AddParam(cmd, $"p{i}", list[i].Value);
            string insert = $"INSERT INTO {def.FullTableName} ({string.Join(", ", list.Select(v => Dialect.Quote(v.Key)))}) "
                          + $"VALUES ({string.Join(", ", list.Select((v, i) => Dialect.Param($"p{i}")))})";
            // 自動編號由資料庫產生，新增後取回（SQL Server：SCOPE_IDENTITY；Oracle：RETURNING；MySQL：LAST_INSERT_ID）
            object identity = Dialect.InsertReturningIdentity(cmd, insert, def.MasterKeys.FirstOrDefault(k => k.IsIdentity)?.Column);

            // 新增成功後，用主鍵把這筆讀回來，加到查詢結果並顯示
            if (HasKey)
            {
                // 主鍵值：自動編號用資料庫產生的值，其他用剛輸入的值（主鍵沒有輸入時找不到，就讀不回來）
                var key = def.MasterKeys.ToDictionary(k => k.Column, k => k.IsIdentity ? identity
                    : values.FirstOrDefault(v => v.Key.Equals(k.Column, StringComparison.OrdinalIgnoreCase)).Value ?? DBNull.Value);
                DataRow row = LoadRowByKey(key);
                if (row != null)
                {
                    if (results.Columns.Count == 0) results = row.Table.Clone();
                    results.ImportRow(row);
                    current = results.Rows.Count - 1;
                }
            }
            ShowCurrent();
            SetMode(Mode.Browse);
            Audit.Write(def.FormKey, def.TableName, "新增", HasCurrent && HasKey ? Audit.KeyText(CurrentKey()) : null,
                        values.ToDictionary(v => v.Key, v => Audit.Format(v.Value)));
            if (notify && !quietSave) MessageBox.Show("新增完成。", "新增");
            AfterSave(HasCurrent && HasKey ? CurrentKey() : null, closing: !HasDetail);   // 有單身時等單身存檔再關
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("新增失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void UpdateRecord()
    {
        // SQL 清單上直接改的資料先存回去（存失敗就停在修改，不動單頭）
        int saved = SaveInlineSqlEdits();
        if (saved < 0) return;
        if (!HasMasterTable)
        {
            SetMode(Mode.Browse);
            LoadSqlLists();
            if (saved > 0) MessageBox.Show($"修改完成（{saved} 筆）。", "修改");
            return;
        }
        var values = CollectValues();
        if (values == null) return;
        var pending = PendingDetail();                     // 跟單頭一起改的單身
        if (pending == null) return;
        // 修改模式不改主鍵；有修改、修改日欄位就自動填登入帳號、現在時間
        var changes = values.Where(v => !v.Key.IsKey).ToDictionary(v => v.Key.Column, v => v.Value, StringComparer.OrdinalIgnoreCase);
        StampUser(changes, "修改", update: true);
        if (UpdateValues(changes, notify: pending.Count == 0) && pending.Count > 0)
            SaveInlineDetail(pending, "修改完成");
    }

    /// <summary>修改目前這筆單頭（key = 欄位名稱，不含主鍵）；成功後重讀並顯示</summary>
    /// <param name="notify">false = 不跳完成訊息（單身接著存，由單身存檔一起提示）</param>
    private bool UpdateValues(Dictionary<string, object> values, string doneMessage = "修改完成。", bool notify = true,
                              Dictionary<string, object> extra = null)
    {
        extra ??= new Dictionary<string, object>();
        if (values.Count == 0 && extra.Count == 0)
        {
            SetMode(Mode.Browse);
            return true;
        }
        try
        {
            // 稽核紀錄要記修改前的值
            DataRow before = null;
            if (HasCurrent)
            {
                var copy = results.Clone();
                copy.ImportRow(results.Rows[current]);
                before = copy.Rows[0];
            }
            string keyText = HasCurrent && HasKey ? Audit.KeyText(CurrentKey()) : null;
            using var conn = Dialect.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();          // 單頭和「存回資料表」一起存，失敗全部還原
            if (values.Count > 0)
            {
                using var cmd = Dialect.CreateCommand(conn);
                cmd.Transaction = tran;
                var list = values.ToList();
                for (int i = 0; i < list.Count; i++)
                    Dialect.AddParam(cmd, $"p{i}", list[i].Value);
                cmd.CommandText = $"UPDATE {def.FullTableName} SET {string.Join(", ", list.Select((v, i) => $"{Dialect.Quote(v.Key)} = {Dialect.Param($"p{i}")}"))} "
                                + "WHERE " + AddKeyCondition(cmd, CurrentKey());
                if (cmd.ExecuteNonQuery() == 0)
                {
                    tran.Rollback();
                    MessageBox.Show("找不到原本的資料，可能已被其他人刪除。", "修改");
                    return false;
                }
            }
            SaveExtraValues(conn, tran, HasCurrent ? results.Rows[current] : null, extra);
            tran.Commit();
            // 生效 / 取消生效也走這裡（doneMessage 是「已生效。」之類）
            string action = doneMessage == "修改完成。" ? "修改" : doneMessage.TrimEnd('。').Replace("已", "");
            if (values.Count > 0) Audit.Write(def.FormKey, def.TableName, action, keyText, Audit.Changes(before, values));
            if (HasCurrent) ApplyExtraValues(results.Rows[current], extra);
            RefreshCurrentRow();
            ShowCurrent();
            SetMode(Mode.Browse);
            if (notify)
            {
                if (!quietSave) MessageBox.Show(doneMessage, Text);
                AfterSave(HasCurrent && HasKey ? CurrentKey() : null);
            }
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("修改失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>刪除目前這筆（會先詢問；有單身時連同明細一起刪）；回傳是否真的刪除了</summary>
    private bool DeleteRecord()
    {
        if (!HasCurrent || !HasKey) return false;
        bool withDetail = details.Any(p => p.Def.Links.Count > 0);
        string question = withDetail ? "確定要刪除這筆資料（連同單身明細）嗎？" : "確定要刪除這筆資料嗎？";
        if (MessageBox.Show(question, "刪除", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();             // 單身、單頭一起刪，失敗就全部不變
            using var cmd = Dialect.CreateCommand(conn);
            cmd.Transaction = tran;
            foreach (var part in details.Where(p => p.Def.Links.Count > 0))
            {
                cmd.CommandText = $"DELETE FROM {part.Def.FullTableName(Dialect)} WHERE " + AddDetailCondition(cmd, part);
                cmd.ExecuteNonQuery();
                cmd.Parameters.Clear();
            }
            cmd.CommandText = $"DELETE FROM {def.FullTableName} WHERE " + AddKeyCondition(cmd, CurrentKey());
            int rows = cmd.ExecuteNonQuery();
            tran.Commit();
            Audit.Write(def.FormKey, def.TableName, "刪除", Audit.KeyText(CurrentKey()), withDetail ? "連同單身明細" : null);
            RemoveCurrentRow();
            MessageBox.Show(rows > 0 ? "已刪除。" : "找不到這筆資料，可能已被其他人刪除。", "刪除");
            AfterSave(null);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("刪除失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>從查詢結果拿掉目前這筆，改顯示原本的下一筆（刪的是最後一筆就顯示新的最後一筆）</summary>
    private void RemoveCurrentRow()
    {
        if (!HasCurrent) return;
        results.Rows.RemoveAt(current);
        if (current >= results.Rows.Count) current = results.Rows.Count - 1;
        ShowCurrent();
        SetMode(Mode.Browse);
    }

    /// <summary>取出要寫回資料庫的欄位值並檢查必填；有問題時顯示訊息並回傳 null</summary>
    private Dictionary<FieldDefinition, object> CollectValues()
    {
        var values = new Dictionary<FieldDefinition, object>();
        RecalcFormulas();                                  // 有公式的欄位用最新的值存檔
        try
        {
            foreach (var f in def.Fields.Where(f => !f.NoEntry && !f.IsIdentity && !f.IsJoin && !f.IsCalculated && !f.QueryOnly))   // 單頭 JOIN、計算欄位、只當查詢條件的欄位不寫回資料庫
                values[f] = GetValue(f);
        }
        catch (FormatException ex)
        {
            MessageBox.Show(ex.Message, "提醒");
            return null;
        }
        var empty = values.Where(v => (v.Value == DBNull.Value && !v.Key.IsNullable)
                                   || (v.Key.IsKey && v.Value is string s && s.Trim() == ""))
                          .Select(v => v.Key.Label).ToList();
        if (empty.Count > 0)
        {
            MessageBox.Show("請輸入：" + string.Join("、", empty), "提醒");
            return null;
        }
        if (values.Count == 0)
        {
            MessageBox.Show("畫面上沒有可以存檔的欄位。", "提醒");
            return null;
        }
        return values;
    }

    // ================= 讀取單筆 =================

    private Dictionary<string, object> CurrentKey() => KeyOf(current);

    /// <summary>查詢結果第 row 筆的主鍵值</summary>
    private Dictionary<string, object> KeyOf(int row) =>
        def.MasterKeys.ToDictionary(k => k.Column, k => results.Rows[row][k.Column]);

    /// <summary>
    /// 用主鍵讀一筆；JOIN 的是一對多（例如只用單號 JOIN 分期付款）時同一個主鍵會讀出好幾筆，
    /// 有給 like（原本畫面上那筆）就挑欄位值跟它一樣最多的，才不會每次重讀都跳回第一筆
    /// </summary>
    private DataRow LoadRowByKey(Dictionary<string, object> key, DataRow like = null)
    {
        using var conn = Dialect.Open(def.ConnectionString);
        using var cmd = Dialect.CreateCommand(conn);
        // 單頭 JOIN 用到清單 SQL 才有的欄位時，來源改成「資料表 + 清單 SQL」的子查詢（見 ReloadSource）
        var (cte, from) = ReloadSource(cmd);
        cmd.CommandText = cte + $"SELECT {SelectColumns()} FROM {MasterFrom(null, from)} WHERE " + AddKeyCondition(cmd, key, GridSql.BaseAlias);
        var table = Dialect.Fill(cmd);
        if (table.Rows.Count <= 1 || like == null || like.RowState is DataRowState.Detached or DataRowState.Deleted)
            return table.Rows.Count > 0 ? table.Rows[0] : null;
        var columns = table.Columns.Cast<DataColumn>().Select(c => c.ColumnName).Where(like.Table.Columns.Contains).ToList();
        return table.Rows.Cast<DataRow>().OrderByDescending(r => columns.Count(c => Equals(r[c], like[c]))).First();
    }

    /// <summary>用主鍵重讀目前這筆，更新到查詢結果裡；資料已不存在時回傳 false</summary>
    private bool RefreshCurrentRow()
    {
        if (!HasCurrent || !HasKey) return HasCurrent;
        try
        {
            DataRow fresh = LoadRowByKey(CurrentKey(), results.Rows[current]);
            if (fresh == null) return false;
            CopyFreshValues(results.Rows[current], fresh);
            partialRows?.Remove(results.Rows[current]);
            ShowCurrent();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("讀取資料失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>
    /// 把用主鍵重讀的值寫回查詢結果的那一列（查詢結果沒有的欄位略過）。
    /// 清單查詢（清單 SQL）跟重讀（單頭資料表）同名欄位的型別可能不一樣，例如清單 SQL 把「結案」算成數字、資料表存的是 'No'：
    /// 先試著轉成查詢結果那一欄的型別，轉不了就把那一欄改成可以放任何值，不會「Couldn't store &lt;No&gt; in 結案 Column」
    /// </summary>
    private static void CopyFreshValues(DataRow target, DataRow fresh)
    {
        foreach (DataColumn col in fresh.Table.Columns)
        {
            var dest = target.Table.Columns[col.ColumnName];
            if (dest == null) continue;
            object value = fresh[col];
            if (value != DBNull.Value && dest.DataType != typeof(object) && !dest.DataType.IsInstanceOfType(value))
            {
                try { value = Convert.ChangeType(value, dest.DataType, System.Globalization.CultureInfo.InvariantCulture); }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
                {
                    dest = WidenColumn(dest);
                }
            }
            target[dest] = value;
        }
    }

    /// <summary>把查詢結果的一欄換成型別 object 的同名欄位（位置、各列的值與狀態不變）；有限制條件拿不掉時維持原欄位</summary>
    private static DataColumn WidenColumn(DataColumn old)
    {
        var table = old.Table;
        if (!table.Columns.CanRemove(old)) return old;
        string name = old.ColumnName;
        int ordinal = old.Ordinal;
        var wide = new DataColumn(name + "\u0001", typeof(object)) { Caption = old.Caption, AllowDBNull = true };
        table.Columns.Add(wide);
        foreach (DataRow r in table.Rows)
        {
            if (r.RowState is DataRowState.Deleted or DataRowState.Detached) continue;
            bool unchanged = r.RowState == DataRowState.Unchanged;
            r[wide] = r[old];
            if (unchanged) r.AcceptChanges();
        }
        table.Columns.Remove(old);
        wide.ColumnName = name;
        wide.SetOrdinal(ordinal);
        return wide;
    }

    /// <summary>組出「主鍵 = 值」條件，參數名稱用 k0、k1…；tableAlias = 查詢單頭（有別名 T0）時加在欄位前面</summary>
    private string AddKeyCondition(DbCommand cmd, Dictionary<string, object> key, string tableAlias = null)
    {
        var conditions = new List<string>();
        int i = 0;
        foreach (var k in key)
        {
            conditions.Add($"{(tableAlias != null ? Dialect.Quote(tableAlias) + "." : "")}{Dialect.Quote(k.Key)} = {Dialect.Param($"k{i}")}");
            Dialect.AddParam(cmd, $"k{i}", k.Value);
            i++;
        }
        return string.Join(" AND ", conditions);
    }

    // ================= 欄位控制項 =================

    private void ShowCurrent()
    {
        // 清單查詢沒讀的欄位：切到這一筆時補讀（按鈕的 @欄位、列印、編輯視窗都取得到）
        if (HasCurrent) EnsureFullRow(results.Rows[current]);
        // 有單頭清單時，欄位只當查詢條件：點選清單不帶入，查詢完也清空（資料看清單、編輯用雙擊的編輯視窗）
        if (HasCurrent && listGrid == null)
        {
            // 自訂查詢的 SELECT 不一定有每個欄位，沒有的就空白
            // 只當查詢條件的欄位不顯示資料
            foreach (var f in def.Fields.Where(f => !f.IsTextLabel && !(f.IsVariable && !results.Columns.Contains(f.Column))))    // 文字標籤另外用執行後動作帶出；自建欄位保留輸入的值
                SetValue(f,!f.QueryOnly && results.Columns.Contains(f.Column) ? results.Rows[current][f.Column] : null);
            object ValueOf(string name)
            {
                var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (field != null) return GetValue(field);
                return results.Columns.Contains(name) ? results.Rows[current][name] : null;
            }
            ButtonRunner.RefreshTextLabels(inputs, def.ConnectionString, ValueOf);
            ButtonRunner.RunAfterShow(inputs, def.ConnectionString, ValueOf);           // 元件的顯示後動作
        }
        else
        {
            ClearInputs();
            // 別的畫面開啟時帶進來的參數（例如廠商編號）：查無資料時也顯示在欄位上，JOIN 欄位跟著帶出，至少看得到單頭是誰
            if (!HasCurrent && listGrid == null && FillParams()) RefreshJoinFields(def.Joins, force: true);
        }
        FillParamLabels();
        RecalcFormulas();
        LoadDetail();
        LoadSqlLists();
        SyncList();
    }

    /// <summary>
    /// 自建欄位（不對應資料表的輸入欄位）：開啟時傳入同名的參數當預設值；
    /// 值改了、離開欄位時，SQL 用到 @這個欄位 的 SQL 清單重查（當查詢參數用）
    /// </summary>
    private void HookVariables()
    {
        // 自建欄位不會「新增」，預設值在開啟時就帶入（傳入同名參數時以參數為準）
        var variables = def.Fields.Where(f => f.IsVariable && !f.HasFormula).ToList();
        DefaultValue.FillInputs(variables.Where(f => !string.IsNullOrWhiteSpace(f.DefaultValue)).ToDictionary(f => f, f => inputs[f]), def.ConnectionString);
        foreach (var f in variables)
        {
            if (openParams.TryGetValue(f.Column, out var value) && value != null && value != DBNull.Value) SetValue(f, value);
            var input = inputs[f];
            string last = Convert.ToString(GetValue(f));
            void Changed()
            {
                string now = Convert.ToString(GetValue(f));
                if (now == last) return;
                last = now;
                var uses = sqlGrids.Where(x => !string.IsNullOrWhiteSpace(x.Def.Sql) && ButtonRunner.ParameterNames(x.Def.Sql).Any(n => n.Equals(f.Column, StringComparison.OrdinalIgnoreCase))).ToList();
                if (uses.Count > 0) LoadSqlLists(uses);
            }
            input.Leave += (s, e) => Changed();
            // 下拉選單、勾選框、日期、選項按鈕：選了就算數，不用等離開
            if (input is ComboBox { DropDownStyle: ComboBoxStyle.DropDownList } cb) cb.SelectionChangeCommitted += (s, e) => Changed();
            else if (input is CheckBox chk) chk.CheckedChanged += (s, e) => { if (chk.Focused) Changed(); };
            else if (input is DateTimePicker dtp) dtp.CloseUp += (s, e) => Changed();
            if (input is TextBox tb) tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) Changed(); };
        }
    }

    /// <summary>
    /// Grid 的標題、群組標題寫 @名稱（例如 @D0）：顯示畫面上那個欄位的值（再找目前這筆、開啟時的傳入參數）；
    /// 畫面上任何欄位的值改了（輸入、公式重算、切換資料）就重新帶入
    /// </summary>
    private void HookHeaderParams()
    {
        var grids = AllGrids().Select(x => x.Grid).Where(GridCells.HasHeaderParams).ToList();
        if (grids.Count == 0) return;
        object ValueOf(string name)
        {
            var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (field != null) return GetValue(field);
            if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
            return openParams.TryGetValue(name, out var v) ? v : null;
        }
        foreach (var grid in grids) GridCells.UseHeaderParams(grid, ValueOf);
        void Refresh(object s, EventArgs e) { foreach (var grid in grids) GridCells.RefreshHeaderParams(grid); }
        foreach (var input in inputs.Values)
        {
            input.TextChanged += Refresh;
            if (input is DateTimePicker dtp) dtp.ValueChanged += Refresh;
            if (input is CheckBox cb) cb.CheckedChanged += Refresh;
        }
        Shown += Refresh;                                   // 預設值、傳入參數、公式都帶好之後再帶一次
    }

    /// <summary>重查 SQL 清單：@名稱 先取目前這筆單頭的值，再找畫面上的欄位、開啟時的傳入參數</summary>
    private void LoadSqlLists() => LoadSqlLists(sqlGrids);

    private void LoadSqlLists(IEnumerable<(GridDefinition Def, DataGridView Grid)> which)
    {
        foreach (var (g, grid) in which.ToList())
        {
            try
            {
                // @參數的值先在畫面的執行緒取好（要讀輸入框），再到背景查詢；久一點就顯示「查詢中…」
                var values = ButtonRunner.ParameterNames(g.Sql).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(name => name, name =>
                {
                    if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
                    var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (field != null) return GetValue(field);
                    return openParams.TryGetValue(name, out var v) ? v : null;
                }, StringComparer.OrdinalIgnoreCase);
                string sql = SqlList.Compose(def.ConnectionString, g.Sql, g.Columns, g.Joins);
                grid.DataSource = Loading.Run(this, $"讀取「{g.Title}」…",
                    () => SqlList.Load(def.ConnectionString, sql, name => values.TryGetValue(name, out var v) ? v : null));
                RunGridAfterChange(g, grid);                // 清單加總計算（資料換了一定重算）
            }
            catch (Exception ex)
            {
                grid.DataSource = null;
                MessageBox.Show($"讀取「{g.Title}」失敗：{ex.Message}", "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void ClearInputs()
    {
        foreach (var f in def.Fields.Where(f => !f.IsTextLabel && !f.IsVariable)) SetValue(f, null);     // 文字標籤保留文字，自建欄位保留輸入的值（查詢參數）
    }

    /// <summary>開啟時帶進來的參數填到同名的單頭欄位（JOIN、計算欄位除外）；有填到任何欄位回傳 true</summary>
    private bool FillParams()
    {
        bool any = false;
        foreach (var f in def.Fields.Where(f => !f.IsJoin && !f.IsCalculated && !f.QueryOnly))
        {
            if (!openParams.TryGetValue(f.Column, out var value) || value == null || value == DBNull.Value) continue;
            SetValue(f, value);
            any = true;
        }
        return any;
    }

    /// <summary>
    /// 傳入參數裡跟文字標籤同名的（例如 標籤1=@COMPANY）：文字標籤顯示傳進來的值，切換資料也保留
    /// （文字標籤每次顯示資料都會先恢復原本的文字，所以放在最後）
    /// </summary>
    private void FillParamLabels()
    {
        foreach (var f in def.Fields.Where(f => f.IsTextLabel))
            if (openParams.TryGetValue(f.Column, out var value) && value != null && value != DBNull.Value)
                SetValue(f, value);
    }

    // ================= 單身 =================

    /// <summary>畫面上所有的 Grid：單身、SQL 清單、單頭清單</summary>
    private IEnumerable<(GridDefinition Def, DataGridView Grid)> AllGrids()
    {
        foreach (var part in details) yield return (part.Def, part.Grid);
        foreach (var x in sqlGrids) yield return x;
        if (listGrid != null) yield return (listDef, listGrid);
    }

    private bool runningGridAfterChange;

    /// <summary>
    /// Grid 的「執行後動作」：一行一組「畫面欄位=公式」，例如 AMOUNT=SUM(金額)。SUM(欄位) 先找這個 Grid，沒有再找其他 Grid；
    /// 公式裡的其他名稱取畫面上的欄位、目前這筆、開啟時的傳入參數。資料表的欄位只在新增、修改時填（按確定一起存），文字標籤一直顯示
    /// </summary>
    private void RunGridAfterChange(GridDefinition g, DataGridView grid)
    {
        if (runningGridAfterChange || string.IsNullOrWhiteSpace(g.AfterChange)) return;
        runningGridAfterChange = true;
        try
        {
            GridCells.RunAfterChange(g.AfterChange, inputs, mode is Mode.Insert or Mode.Modify, name =>
            {
                var field = inputs.Keys.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (field != null) return GetValue(field);
                if (HasCurrent && results.Columns.Contains(name)) return results.Rows[current][name];
                return openParams.TryGetValue(name, out var param) ? param : null;
            }, (function, column) =>
            {
                var source = GridCells.HasColumn(grid, column) ? grid
                           : AllGrids().Select(x => x.Grid).FirstOrDefault(x => GridCells.HasColumn(x, column));
                if (source == null)
                {
                    if (grid.DataSource == null) throw new OperationCanceledException();   // 清單還沒有資料：等資料進來再算
                    throw new FormatException($"清單沒有「{column}」這個欄位");
                }
                return GridCells.Aggregate(source, function, column);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // 算不出來時說明原因（每個畫面只提醒一次），不要默默留白
            if (!afterChangeWarned)
            {
                afterChangeWarned = true;
                string message = $"「{g.Title}」的清單加總計算失敗：{ex.Message}{Environment.NewLine}{Environment.NewLine}{g.AfterChange}";
                void Show() => MessageBox.Show(this, message, "清單加總計算", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (IsHandleCreated) BeginInvoke(Show);
                else Shown += (s, e) => BeginInvoke(Show);      // 畫面還沒建好（開啟時就查）：顯示出來再提醒
            }
        }
        finally { runningGridAfterChange = false; }
    }

    private bool afterChangeWarned;

    /// <summary>每個 Grid 的清單加總計算都再算一次（SQL 清單重查後、畫面顯示出來後）</summary>
    private void RunAllGridAfterChanges()
    {
        foreach (var (g, grid) in AllGrids()) RunGridAfterChange(g, grid);
    }

    private static bool IsLinkColumn(DetailPart part, string detailColumn) =>
        part.Def.Links.Any(l => string.Equals(l.Detail, detailColumn, StringComparison.OrdinalIgnoreCase));

    /// <param name="connectionString">下拉選單欄位的選項 SQL 用</param>
    private static DataGridView CreateDetailGrid(GridDefinition g, string connectionString)
    {
        var grid = new DataGridView
        {
            Bounds = new Rectangle(g.X, g.Y, g.Width, g.Height),
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            SelectionMode = DataGridViewSelectionMode.RowHeaderSelect,
            RowHeadersWidth = 30,
        };
        GridCells.ApplyGridLines(grid);
        // 欄位依「輸入方式」建立：文字框、下拉選單、勾選框、日期選擇
        foreach (var c in g.Columns.Where(GridCells.ShownInGrid))
        {
            // 生效欄位（輸入方式沒特別設定時）：不管欄位是文字還是數字，都顯示成唯讀的勾選框
            bool effective = c.CellType == GridCellKind.自動 && !TypeHelper.IsBool(c.DataType)
                             && c.Column.Equals(g.EffectiveColumn ?? "", StringComparison.OrdinalIgnoreCase);
            DataGridViewColumn col = effective ? GridCells.CreateEffectiveColumn(c) : GridCells.CreateColumn(c, connectionString);
            col.SortMode = DataGridViewColumnSortMode.NotSortable;   // 不排序，列的順序才會跟資料一致
            grid.Columns.Add(col);
        }
        GridCells.HookEffectiveColumn(grid);
        GridCells.HookThousands(grid);                                // 金額欄位顯示千分號
        GridCells.ApplyHeaderColors(grid, g.HeaderBackColor, g.HeaderForeColor);
        GridCells.HookHeaderGroups(grid, g.HeaderGroupBackColor);     // 有群組標題時顯示兩層標題
        if (g.FillColumns) GridCells.ApplyFill(grid);                 // 欄寬依比例填滿整個 Grid
        else if (g.AutoFitColumns) GridCells.HookAutoFit(grid);      // 查出資料後欄寬依內容調整
        grid.DataError += (s, e) =>
        {
            e.ThrowException = false;
            if (GridCells.IgnoreDisplayError(grid, e)) return;     // 下拉選單裡沒有的值：顯示空白，不跳訊息
            // 只有輸入的值存不進去時才提醒（例如數字欄打了文字）；瀏覽時點到下拉選單對不上的值（顯示、進入格子、切換列）不跳訊息
            if (grid.ReadOnly || !e.Context.HasFlag(DataGridViewDataErrorContexts.Commit) || GridCells.IsUnlistedComboValue(grid, e)) return;
            string header = grid.Columns[e.ColumnIndex].HeaderText;
            MessageBox.Show($"第 {e.RowIndex + 1} 列「{header}」的格式不正確。", "提醒");
        };
        return grid;
    }

    /// <summary>讀取目前單頭的明細（每個單身：關聯欄位 = 單頭的值）</summary>
    private void LoadDetail()
    {
        foreach (var part in details) LoadDetail(part);
    }

    /// <param name="empty">true = 只要欄位、不要資料（新增單頭時讓單身可以一起輸入）</param>
    private void LoadDetail(DetailPart part, bool empty = false)
    {
        var gridDef = part.Def;
        var table = new DataTable();
        if (HasCurrent || empty)
        {
            try
            {
                var d = Dialect;
                using var conn = d.Open(def.ConnectionString);
                using var cmd = d.CreateCommand(conn);
                string where = empty ? "1 = 0" : AddDetailCondition(cmd, part, GridSql.BaseAlias);    // 有 JOIN 時，本身的欄位要加別名
                var orderColumns = gridDef.KeyColumns.Count > 0 ? gridDef.KeyColumns : gridDef.Columns.Where(c => !c.IsJoin).Take(1).ToList();
                cmd.CommandText = GridSql.Select(d, gridDef.FullTableName(d), gridDef.Columns, gridDef.Joins, 5000)
                                + (where != "" ? " WHERE " + where : "")
                                + " ORDER BY " + string.Join(", ", orderColumns.Select(c => GridSql.Base(d, c.Column)))
                                + d.Limit(5000);
                table = d.Fill(cmd);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"讀取單身「{gridDef.Title ?? gridDef.TableName}」失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        // 新增明細時，關聯欄位自動帶入目前單頭的值
        table.TableNewRow += (s, e) =>
        {
            // 新增明細時先帶入欄位的預設值
            foreach (var c in gridDef.Columns.Where(c => !string.IsNullOrWhiteSpace(c.EditDefaultValue) && e.Row.Table.Columns.Contains(c.Column)))
            {
                // SQL 的預設值：@名稱 取這筆明細已經帶好的值，沒有就取單頭目前這筆
                try
                {
                    e.Row[c.Column] = DefaultValue.Resolve(c.EditDefaultValue, def.ConnectionString, name =>
                        e.Row.Table.Columns.Contains(name) && e.Row[name] != DBNull.Value ? e.Row[name]
                        : mode is Mode.Insert or Mode.Modify && def.Fields.FirstOrDefault(f => !f.IsCalculated && f.Column.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } hf ? GetValue(hf)
                        : HasCurrent && results.Columns.Contains(name) ? results.Rows[current][name] : null) ?? DBNull.Value;
                }
                catch (Exception) { }                           // 型別對不上、SQL 錯誤就不帶
            }
            if (!HasCurrent || mode == Mode.Insert) return;    // 新增單頭時，關聯欄位等單頭存檔後再帶
            foreach (var (master, detail) in gridDef.Links)
                if (e.Row.Table.Columns.Contains(detail))
                    e.Row[detail] = results.Rows[current][master];
        };
        GridCells.FillEmptyFormulas(table, gridDef.Columns, MasterValueOf); // 公式欄位沒存值：讀進來就算出來顯示
        GridCells.HookFormulas(table, gridDef.Columns, MasterValueOf);      // 數量、單價改了，金額跟著重算（可以用單頭畫面上的欄位）
        part.Table = table;
        part.Grid.DataSource = part.Table;
        // 逐筆顯示：換了單頭回到第一筆，同一筆單頭重讀（例如修改明細後）停在原本那筆
        part.View?.Bind(HasCurrent && !empty ? string.Join("\u001f", gridDef.Links.Select(l => Convert.ToString(results.Rows[current][l.Master]))) : null);
    }

    /// <summary>組出「單身關聯欄位 = 目前單頭的值」條件，參數名稱用 m0、m1…；沒有關聯欄位時回傳空字串</summary>
    /// <param name="row">查詢結果的第幾筆；null = 目前這筆</param>
    private string AddDetailCondition(DbCommand cmd, DetailPart part, string tableAlias = null, int? row = null)
    {
        var conditions = new List<string>();
        int i = 0;
        foreach (var (master, detail) in part.Def.Links)
        {
            conditions.Add($"{(tableAlias != null ? Dialect.Quote(tableAlias) + "." : "")}{Dialect.Quote(detail)} = {Dialect.Param($"m{i}")}");
            Dialect.AddParam(cmd, $"m{i}", results.Rows[row ?? current][master]);
            i++;
        }
        return string.Join(" AND ", conditions);
    }

    private void BeginDetail()
    {
        if (!HasDetail || !HasCurrent) return;
        SetMode(Mode.Detail);
    }

    /// <summary>
    /// 單身存檔：每個單身新增的列 INSERT、改過的列 UPDATE、刪掉的列 DELETE，全部單身在同一個交易裡，
    /// 任何一筆失敗就全部不變（像 4GL 單身的 BEGIN WORK / COMMIT WORK）
    /// </summary>
    /// <param name="doneMessage">完成訊息的開頭（跟單頭一起存時是「新增完成」「修改完成」）；回傳是否存好（沒有異動也算）</param>
    private bool SaveDetail(string doneMessage = null)
    {
        var changes = new List<(DetailPart Part, List<DataRow> Rows)>();
        foreach (var part in details)
        {
            part.Grid.EndEdit();
            if (BindingContext[part.Table] is CurrencyManager cm) cm.EndCurrentEdit();
            DropBlankRows(part);
            var rows = part.Table.Rows.Cast<DataRow>().Where(r => r.RowState != DataRowState.Unchanged).ToList();
            if (rows.Count > 0) changes.Add((part, rows));
        }
        if (changes.Count == 0)
        {
            SetMode(Mode.Browse);
            return true;
        }
        if (changes.Any(c => !ValidateDetail(c.Part, c.Rows))) return false;

        try
        {
            var d = Dialect;
            using var conn = d.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();
            foreach (var (part, changed) in changes)
            foreach (var r in changed)
            {
                var gridDef = part.Def;
                var keys = gridDef.KeyColumns;
                string table = gridDef.FullTableName(d);
                using var cmd = d.CreateCommand(conn);
                cmd.Transaction = tran;
                switch (r.RowState)
                {
                    case DataRowState.Added:
                    {
                        // 空值不寫，讓資料庫預設值生效；關聯欄位一定要寫
                        var cols = gridDef.Columns.Where(c => !c.IsIdentity && (IsLinkColumn(part, c.Column) || (c.Saves && r[c.Column] != DBNull.Value))).ToList();
                        for (int i = 0; i < cols.Count; i++) d.AddParam(cmd, $"p{i}", r[cols[i].Column]);
                        cmd.CommandText = $"INSERT INTO {table} ({string.Join(", ", cols.Select(c => d.Quote(c.Column)))}) "
                                        + $"VALUES ({string.Join(", ", cols.Select((c, i) => d.Param($"p{i}")))})";
                        break;
                    }
                    case DataRowState.Modified:
                    {
                        var cols = gridDef.Columns.Where(c => !c.IsIdentity && c.Saves && !c.IsKey && !IsLinkColumn(part, c.Column)).ToList();
                        if (cols.Count == 0) continue;
                        for (int i = 0; i < cols.Count; i++) d.AddParam(cmd, $"p{i}", r[cols[i].Column]);
                        cmd.CommandText = $"UPDATE {table} SET {string.Join(", ", cols.Select((c, i) => $"{d.Quote(c.Column)} = {d.Param($"p{i}")}"))} "
                                        + "WHERE " + AddOriginalKeyCondition(cmd, r, keys);
                        break;
                    }
                    case DataRowState.Deleted:
                        cmd.CommandText = $"DELETE FROM {table} WHERE " + AddOriginalKeyCondition(cmd, r, keys);
                        break;
                }
                cmd.ExecuteNonQuery();
            }
            tran.Commit();
            foreach (var (part, changed) in changes)
                Audit.Write(def.FormKey, part.Def.TableName, "單身存檔", HasKey ? Audit.KeyText(CurrentKey()) : null, new
                {
                    新增 = changed.Count(r => r.RowState == DataRowState.Added),
                    修改 = changed.Count(r => r.RowState == DataRowState.Modified),
                    刪除 = changed.Count(r => r.RowState == DataRowState.Deleted),
                });
        }
        catch (Exception ex)
        {
            MessageBox.Show((doneMessage != null ? "單頭已存檔，" : "") + "單身儲存失敗（全部未存）：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        LoadDetail();
        SetMode(Mode.Browse);
        MessageBox.Show(doneMessage != null ? $"{doneMessage}（單身 {changes.Sum(c => c.Rows.Count)} 筆異動）。" : $"單身已儲存（{changes.Sum(c => c.Rows.Count)} 筆異動）。",
                        doneMessage != null ? Text : "單身");
        AfterSave(HasCurrent && HasKey ? CurrentKey() : null);
        return true;
    }

    /// <summary>游標停在 Grid 最後的空白列時會多出一列什麼都沒填的新增列：不算異動，拿掉</summary>
    private void DropBlankRows(DetailPart part)
    {
        foreach (var r in part.Table.Rows.Cast<DataRow>().Where(r => r.RowState == DataRowState.Added).ToList())
            if (part.Def.Columns.Where(c => !c.IsIdentity && !IsLinkColumn(part, c.Column) && part.Table.Columns.Contains(c.Column))
                                .All(c => r[c.Column] == DBNull.Value || r[c.Column] is string s && s.Trim() == ""))
                part.Table.Rows.Remove(r);
    }

    /// <summary>單身存檔前的檢查：沒有主鍵不能改、刪；顯示在 Grid 上、不允許 NULL 的欄位要填（關聯欄位存檔時自動帶，不用檢查）</summary>
    private bool ValidateDetail(DetailPart part, List<DataRow> changed)
    {
        string name = details.Count > 1 ? $"單身「{part.Def.Title ?? part.Def.TableName}」" : "單身";
        if (part.Def.KeyColumns.Count == 0 && changed.Any(r => r.RowState is DataRowState.Modified or DataRowState.Deleted))
        {
            MessageBox.Show($"{name}沒有設定主鍵，只能新增明細，不能修改或刪除。請按「取消」放棄修改的部分。", "提醒");
            return false;
        }
        foreach (var r in changed.Where(r => r.RowState != DataRowState.Deleted))
        {
            var empty = part.Def.Columns.FirstOrDefault(c => c.Visible && !c.IsNullable && !c.IsIdentity && !c.NoEntry && !IsLinkColumn(part, c.Column)
                                                          && r.Table.Columns.Contains(c.Column) && r[c.Column] == DBNull.Value);
            if (empty != null)
            {
                MessageBox.Show($"{name}第 {part.Table.Rows.IndexOf(r) + 1} 列請輸入「{empty.Header}」。", "提醒");
                part.Grid.Focus();
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 存檔成功後：記下這筆的主鍵（開啟這個畫面的畫面重新整理時停在這筆）；
    /// 「存檔後關閉並重新整理」時關閉視窗（等成功訊息關掉後才關）
    /// </summary>
    private void AfterSave(Dictionary<string, object> key, bool closing = true)
    {
        Saved = true;
        SavedKey = key;
        if (CloseAfterSave && closing) BeginInvoke(() => DialogResult = DialogResult.OK);
    }

    /// <summary>
    /// 別的畫面（「存檔後關閉並重新整理」）存檔後：用上一次的條件重新查詢，停在 key 那筆；
    /// 還沒查詢過就只查 key 那筆。key 不是這個畫面的資料（開的是別的資料表的畫面）就停在原本那筆。只放 SQL 清單的畫面重查 SQL 清單
    /// </summary>
    private void RefreshResults(IReadOnlyDictionary<string, object> key)
    {
        if (!HasMasterTable)
        {
            LoadSqlLists();
            return;
        }
        var before = HasCurrent && HasKey ? CurrentKey() : null;     // 原本停的那筆
        bool ownKey = key != null && key.Count > 0 && HasKey && key.Keys.All(k => def.MasterKeys.Any(m => m.Column.Equals(k, StringComparison.OrdinalIgnoreCase)));
        if (!ownKey) key = before;
        if (lastQuery is { } last)
        {
            using var cmd = Dialect.CreateCommand(sql: last.Sql);
            foreach (var (name, value) in last.Params)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = value;
                cmd.Parameters.Add(p);
            }
            LoadResults(cmd, quiet: true, partial: last.Partial);
        }
        else if (key != null && key.Count > 0)
            RunQuery(cmd => AddKeyCondition(cmd, key.ToDictionary(k => k.Key, k => k.Value), GridSql.BaseAlias));
        // 停在剛存檔的那筆（刪除時 key 是空的，停在第一筆）
        if (key == null || key.Count == 0 || !key.Keys.All(results.Columns.Contains)) return;
        for (int i = 0; i < results.Rows.Count; i++)
        {
            if (!key.All(k => SameValue(results.Rows[i][k.Key], k.Value))) continue;
            MoveTo(i);
            return;
        }
    }

    /// <summary>主鍵值相同（文字不分大小寫、忽略字尾空白，跟 SQL Server 比對一樣）</summary>
    private static bool SameValue(object a, object b) =>
        Equals(a, b) || (a is string || b is string)
            && string.Equals(Convert.ToString(a)?.TrimEnd(), Convert.ToString(b)?.TrimEnd(), StringComparison.OrdinalIgnoreCase);

    /// <summary>用資料列「改之前」的主鍵值組條件，參數名稱用 k0、k1…</summary>
    private string AddOriginalKeyCondition(DbCommand cmd, DataRow row, List<GridColumnDefinition> keys)
    {
        var conditions = new List<string>();
        for (int i = 0; i < keys.Count; i++)
        {
            conditions.Add($"{Dialect.Quote(keys[i].Column)} = {Dialect.Param($"k{i}")}");
            Dialect.AddParam(cmd, $"k{i}", row[keys[i].Column, DataRowVersion.Original]);
        }
        return string.Join(" AND ", conditions);
    }

    // ================= Grid 單筆編輯視窗 =================

    /// <summary>
    /// 雙擊某一列、或選好列後按 Enter，開啟單筆編輯視窗。
    /// 單擊保留給選取 / 切換單頭，才不會每點一下就跳出視窗
    /// </summary>
    /// <param name="cellsEdit">回傳 true = 清單在格子裡直接修改：雙擊格子是編輯那一格，只有雙擊列標題（最左邊那格）才開編輯視窗，Enter 照一般 Grid 移到下一列</param>
    private void HookEditDialog(DataGridView grid, Action<int> edit, Func<bool> cellsEdit = null)
    {
        grid.CellDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0 || GridCells.LinkOf(grid, e.ColumnIndex) != null) return;   // 「點擊開啟」的欄位點一下就開了
            if (e.ColumnIndex >= 0 && cellsEdit?.Invoke() == true) return;
            edit(e.RowIndex);
        };
        grid.RowHeaderMouseDoubleClick += (s, e) => { if (e.RowIndex >= 0 && cellsEdit?.Invoke() == true) edit(e.RowIndex); };
        grid.KeyDown += (s, e) =>
        {
            if (e.KeyCode != Keys.Enter || mode == Mode.Detail || grid.CurrentRow == null || cellsEdit?.Invoke() == true) return;
            e.SuppressKeyPress = true;                     // 不要讓 Enter 跳到下一列
            edit(grid.CurrentRow.Index);                   // 單頭清單選了多筆時，EditMasterRow 會每筆各開一個視窗
        };
    }

    /// <summary>
    /// 單頭清單雙擊：開啟單筆編輯視窗，裡面可以新增、修改、刪除、首筆～末筆；
    /// index = -1 表示在空白處雙擊（沒有資料時也能開來新增）
    /// </summary>
    private void EditMasterRow(int index)
    {
        if (mode != Mode.Browse) return;
        if (pickMode)
        {
            // 選取視窗：雙擊 = 選這筆帶回
            if (index >= 0 && index < results.Rows.Count)
            {
                if (index != current) MoveTo(index);
                Pick();
            }
            return;
        }
        // 直接新增的空白列、還沒存的列：在清單上輸入，不開編輯視窗
        if (listDef.AllowInsert && index >= 0 && (index >= results.Rows.Count ? index < listGrid.Rows.Count : IsPendingRow(results.Rows[index]))) return;
        // 設了「雙擊開啟畫面」：開別的畫面（或它的編輯視窗），不開本畫面的編輯視窗；空白處雙擊照樣開空白的編輯視窗新增。
        // 「依條件開啟」依這一列的值選畫面；都不符合、也沒有預設的畫面定義檔，就照樣開本畫面的編輯視窗
        if (index >= 0 && index < results.Rows.Count
            && ButtonRunner.ListOpenButton(listDef, listDef.Title ?? def.Title) is { } open)
        {
            if (index != current) MoveTo(index);              // 先移到這筆，畫面欄位的值才是這一列的
            var row = results.Rows[index];
            object ValueOf(string name)
            {
                if (row.Table.Columns.Contains(name)) return row[name];
                var field = def.Fields.FirstOrDefault(f => f.Column.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (field != null) return GetValue(field);
                return openParams.TryGetValue(name, out var v) ? v : null;
            }
            if (ButtonRunner.HasTarget(open, ValueOf))
            {
                ButtonRunner.OpenForm(open, def.SourcePath, this, ValueOf, onSaved: RefreshResults, connectionString: def.ConnectionString);
                return;
            }
        }
        // 清單選了多筆、雙擊（或 Enter）的是其中一筆：每筆各開一個編輯視窗
        var rows = SelectedRowIndexes();
        if (index >= 0 && rows.Count > 1 && rows.Contains(index))
        {
            OpenEditWindows(rows);
            return;
        }
        if (index >= 0 && index < results.Rows.Count && index != current) MoveTo(index);
        OpenEditWindow(index >= 0 && index < results.Rows.Count ? results.Rows[index] : null);
    }

    /// <summary>只開編輯視窗：查到的第一筆開編輯視窗，關了就關掉這個（看不到的）畫面；查不到或沒有單頭清單時提醒後關閉</summary>
    private void OpenEditWindowOnly()
    {
        if (listDef == null)
        {
            EndEditWindowOnly($"「{def.Title}」沒有單頭清單，沒有編輯視窗可以開。請把「直接開編輯視窗」改成 False，改成打開整個畫面。");
            return;
        }
        if (!HasCurrent)
        {
            EndEditWindowOnly($"在「{def.Title}」找不到這筆資料。");
            return;
        }
        OpenEditWindow(results.Rows[current]);
        var dlg = editWindows.LastOrDefault().Dialog;
        if (dlg == null)
        {
            Close();
            return;
        }
        if (dlg.TopLevel)
        {
            dlg.StartPosition = FormStartPosition.Manual;
            var area = Screen.FromPoint(MousePosition).WorkingArea;       // 這個畫面在看不到的地方：編輯視窗放在滑鼠所在螢幕的中間
            dlg.Location = new Point(area.Left + Math.Max(0, (area.Width - dlg.Width) / 2), area.Top + Math.Max(0, (area.Height - dlg.Height) / 2));
        }
        dlg.FormClosed += (s, e) => BeginInvoke(Close);
    }

    private void EndEditWindowOnly(string message)
    {
        MessageBox.Show(message, def.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        BeginInvoke(Close);
    }

    /// <summary>開著的編輯視窗（主畫面關閉時一起關；同一筆不重複開）</summary>
    private readonly List<(RecordNavigatorDialog Dialog, RecordCursor Cursor)> editWindows = new();

    /// <summary>清單選取的每一筆各開一個編輯視窗（一次太多時先確認）</summary>
    private void OpenEditWindows(IList<int> rows)
    {
        if (rows.Count > 10 && MessageBox.Show($"要開 {rows.Count} 個編輯視窗嗎？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (int r in rows) OpenEditWindow(results.Rows[r]);
    }

    /// <summary>
    /// 開一個編輯視窗（不鎖住主畫面，可以同時開好幾個）：每個視窗有自己的「目前這筆」（RecordCursor），
    /// 在視窗裡切換上一筆 / 下一筆不會影響其他視窗；row = null 是空白處雙擊（沒有資料時用來新增）
    /// </summary>
    private void OpenEditWindow(DataRow row)
    {
        // 這一筆已經有視窗開著：切過去
        var existing = editWindows.FirstOrDefault(w => row != null && w.Cursor.CurrentRow == row && !w.Dialog.IsDisposed);
        if (existing.Dialog != null)
        {
            FocusEditWindow(existing.Dialog);
            return;
        }
        listDef.EnsureEditLayout();                         // 沒設計過版面時排成一欄
        var extra = ExtraSave();
        var fields = listDef.EditColumns
            .Select(c =>
            {
                // 清單 SQL 帶出來、「存回資料表」有同名欄位的：可以修改，型別、長度照那張表
                if (extra is { } info && info.Columns.TryGetValue(c.Column, out var t) && c.FromListSql)
                {
                    var f = InputHelper.FromGridColumn(c, false);
                    f.DataType = t.DataType;
                    f.MaxLength = t.MaxLength;
                    f.IsNullable = true;                     // 那張表可能還沒有這一筆，不強制必填
                    return f;
                }
                return InputHelper.FromGridColumn(c, c.NoEntry || c.IsIdentity);
            })
            .ToList();
        // 主鍵：清單欄位的主鍵設定，加上單頭欄位裡勾了主鍵的
        var keyColumns = def.MasterKeys.Select(k => k.Column).ToList();
        foreach (var f in fields) f.IsKey = keyColumns.Contains(f.Column, StringComparer.OrdinalIgnoreCase);
        var cursor = new RecordCursor(this, row);
        var dlg = new RecordNavigatorDialog(cursor, def.Title, fields, listDef.EditFormSize, def.ConnectionString, listDef.EditButtons, def.SourcePath,
                                            listDef.EffectiveColumn, listDef.EditLists, listDef.EditBackColor, listDef.EditFont(body.Font),
                                            listDef.EditTextLabels.Select(f => f.Clone()).ToList())
        {
            ToolbarPrint = listDef.EditPrint,             // 工具列「列印」照編輯視窗版面設計的列印樣板印
            ToolbarPrintMenu = listDef.EditPrintMenu,     // 有列印選單時先開列印視窗（參數 + 各樣板的按鈕）
        };
        // 多個視窗錯開排列，才看得到後面的
        var owner = (TopLevelControl as Form) ?? this;
        int open = editWindows.Count(w => !w.Dialog.IsDisposed);
        dlg.StartPosition = FormStartPosition.Manual;
        var area = Screen.FromControl(owner).WorkingArea;
        var origin = new Point(owner.Left + Math.Max(0, (owner.Width - dlg.Width) / 2), owner.Top + Math.Max(0, (owner.Height - dlg.Height) / 2));
        dlg.Location = new Point(Math.Min(origin.X + open * 28, area.Right - dlg.Width), Math.Min(origin.Y + open * 28, area.Bottom - dlg.Height));
        editWindows.Add((dlg, cursor));
        dlg.FormClosed += (s, e) => editWindows.RemoveAll(w => w.Dialog == dlg);
        if (HostEditWindow?.Invoke(dlg, this) == true) return;      // ERP 系統：開在分頁裡
        dlg.Show(owner);
    }

    /// <summary>
    /// 使用者端的 ERP 外框設定這個，清單點進去的編輯視窗就開成外框裡的分頁（傳入編輯視窗與開它的畫面，回傳 true = 已放進分頁）；
    /// 沒設定（ERP Studio 預覽）= 開成獨立視窗
    /// </summary>
    public static Func<Form, Form, bool> HostEditWindow { get; set; }

    /// <summary>切到分頁裡的編輯視窗（由 ERP 外框設定）</summary>
    public static Action<Form> FocusHostedWindow { get; set; }

    /// <summary>把編輯視窗叫到前面：獨立視窗用 Activate，放在分頁裡的切到那個分頁</summary>
    private static void FocusEditWindow(RecordNavigatorDialog dialog)
    {
        if (dialog.TopLevel) dialog.Activate();
        else FocusHostedWindow?.Invoke(dialog);
    }

    /// <summary>
    /// 一個編輯視窗的「目前這筆」：記住資料列本身（不是第幾筆），別的視窗刪掉資料時才不會跑掉。
    /// 存檔、刪除、重讀時先把主畫面切到這一筆，再用主畫面原本的存檔邏輯
    /// </summary>
    private sealed class RecordCursor : IRecordNavigator
    {
        private readonly RuntimeForm form;
        private DataRow row;

        public RecordCursor(RuntimeForm form, DataRow row)
        {
            this.form = form;
            this.row = row;
        }

        private int Index => row == null ? -1 : form.results.Rows.IndexOf(row);
        private IRecordNavigator Main => form;

        /// <summary>清單排序後查詢結果換成新的資料列：改成記新的那一列</summary>
        public void Remap(IReadOnlyDictionary<DataRow, DataRow> map)
        {
            if (row != null && map.TryGetValue(row, out var moved)) row = moved;
        }

        /// <summary>主畫面切到這一筆（存檔、刪除都是對主畫面的目前這筆做）</summary>
        private void Select()
        {
            int i = Index;
            if (i >= 0 && i != form.current)
            {
                form.current = i;
                form.ShowCurrent();
                form.SetMode(form.mode);
            }
        }

        /// <summary>操作之後，這個視窗跟著主畫面的目前這筆（新增後是新的那筆、刪除後是下一筆）</summary>
        private void Follow() => row = form.HasCurrent ? form.results.Rows[form.current] : null;

        public string FullTableName => Main.FullTableName;
        public int Count => Main.Count;
        public int Current => Index;
        public DataRow CurrentRow => Index >= 0 ? form.EnsureFullRow(row) : null;
        public bool CanModify => Main.CanModify;
        public bool CanInsert => Main.CanInsert;
        public bool CanDelete => Main.CanDelete;
        public bool CanPrint => Main.CanPrint;
        public bool CanApprove => Main.CanApprove;
        public FormPermission Permission => Main.Permission;
        public bool QuietSave { get => form.quietSave; set => form.quietSave = value; }

        public void MoveTo(int index)
        {
            if (index >= 0 && index < form.results.Rows.Count) row = form.results.Rows[index];
        }

        public bool Refresh()
        {
            Select();
            bool ok = Main.Refresh();
            if (!ok) Follow();
            return ok;
        }

        public bool Insert(Dictionary<string, object> values)
        {
            bool ok = Main.Insert(values);
            if (ok) Follow();
            return ok;
        }

        public bool Update(Dictionary<string, object> values)
        {
            Select();
            return Main.Update(values);
        }

        public bool UpdateColumn(string column, object value, string doneMessage)
        {
            Select();
            return Main.UpdateColumn(column, value, doneMessage);
        }

        public bool Delete()
        {
            Select();
            bool ok = Main.Delete();
            if (ok) Follow();
            return ok;
        }
    }

    // ---- 給單筆編輯視窗呼叫（IRecordNavigator）----
    string IRecordNavigator.FullTableName => def.FullTableName;
    int IRecordNavigator.Count => results.Rows.Count;
    int IRecordNavigator.Current => current;
    DataRow IRecordNavigator.CurrentRow => HasCurrent ? EnsureFullRow(results.Rows[current]) : null;
    bool IRecordNavigator.CanModify => HasKey && perm.Modify;
    bool IRecordNavigator.CanInsert => perm.Insert;
    bool IRecordNavigator.CanDelete => HasKey && perm.Delete;
    bool IRecordNavigator.CanPrint => perm.Print;
    bool IRecordNavigator.CanApprove => HasKey && perm.Approve;
    FormPermission IRecordNavigator.Permission => perm;
    void IRecordNavigator.MoveTo(int index) => MoveTo(index);
    bool IRecordNavigator.Refresh()
    {
        if (RefreshCurrentRow()) return true;
        MessageBox.Show("這筆資料已不存在，可能已被其他人刪除。", "提醒");
        RemoveCurrentRow();
        return false;
    }
    bool IRecordNavigator.Insert(Dictionary<string, object> values)
    {
        values = new Dictionary<string, object>(values, StringComparer.OrdinalIgnoreCase);
        var extra = SplitExtraValues(values);              // 「存回資料表」的欄位不寫進單頭資料表
        if (!InsertValues(values)) return false;
        if (extra.Count == 0 || !HasCurrent) return true;
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();
            SaveExtraValues(conn, tran, results.Rows[current], extra);
            tran.Commit();
            ApplyExtraValues(results.Rows[current], extra);
            ShowCurrent();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"單頭已新增，但存回「{listDef?.EditTable}」失敗：{ex.Message}", "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        return true;
    }
    bool IRecordNavigator.QuietSave { get => quietSave; set => quietSave = value; }
    bool IRecordNavigator.Update(Dictionary<string, object> values)
    {
        values = new Dictionary<string, object>(values, StringComparer.OrdinalIgnoreCase);
        var extra = SplitExtraValues(values);              // 「存回資料表」的欄位另外存回那張表（同一個交易）
        StampUser(values, "修改", update: true);
        return UpdateValues(values, extra: extra);
    }
    bool IRecordNavigator.UpdateColumn(string column, object value, string doneMessage)
    {
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [column] = value };
        // 生效 / 取消生效：有「生效欄位 + 日」（例如核准日）就一起寫入現在時間 / 清空
        if (column.Equals(listDef?.EffectiveColumn ?? "", StringComparison.OrdinalIgnoreCase) && TableHas(column + "日"))
            values[column + "日"] = GridDefinition.IsEffectiveValue(value) ? DateTime.Now : DBNull.Value;
        // 有設定核准人欄位：生效寫入登入帳號、取消生效清空
        if (column.Equals(listDef?.EffectiveColumn ?? "", StringComparison.OrdinalIgnoreCase) && EffectiveUserColumn is { } userColumn)
            values[userColumn] = EffectiveUserValue(GridDefinition.IsEffectiveValue(value));
        return UpdateValues(values, doneMessage);
    }
    bool IRecordNavigator.Delete() => DeleteRecord();

    /// <summary>
    /// 單身的某一列：瀏覽時改完直接存回資料表；
    /// 在「單身」輸入中則只改 Grid 上的資料，等按「確定」時跟其他明細一起存
    /// </summary>
    private void EditDetailRow(DetailPart part, int index)
    {
        var gridDef = part.Def;
        if (index < 0 || index >= part.Grid.Rows.Count) return;
        if (part.Grid.Rows[index].DataBoundItem is not DataRowView view) return;   // 最後一列的「新增列」還沒有資料
        DataRow row = view.Row;
        bool inDetailMode = mode == Mode.Detail;
        if (!inDetailMode && mode != Mode.Browse) return;
        if (!inDetailMode && !perm.Modify)
        {
            MessageBox.Show("你沒有修改這個畫面的權限。", "提醒");
            return;
        }
        var keys = gridDef.KeyColumns;
        if (!inDetailMode && keys.Count == 0)
        {
            MessageBox.Show("單身沒有設定主鍵，不能修改明細。", "提醒");
            return;
        }
        // 主鍵只有剛新增、還沒存的明細可以改；關聯欄位、自動編號、只顯示欄位都不能改
        bool keyEditable = inDetailMode && row.RowState == DataRowState.Added;
        gridDef.EnsureEditLayout();
        var fields = gridDef.EditColumns
            .Select(c => InputHelper.FromGridColumn(c, c.NoEntry || c.IsIdentity || IsLinkColumn(part, c.Column) || (c.IsKey && !keyEditable)))
            .ToList();
        using var dlg = new RecordEditDialog($"{(inDetailMode ? "編輯" : "修改")}明細：{gridDef.Title ?? gridDef.TableName}", fields, col => row[col],
                                             gridDef.EditFormSize, def.ConnectionString, gridDef.EditButtons, def.SourcePath, gridDef.EditLists, gridDef.EditBackColor, gridDef.EditFont(body.Font), perm);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Values.Count == 0) return;

        if (inDetailMode)
        {
            try
            {
                foreach (var (col, value) in dlg.Values) row[col] = value;
            }
            catch (Exception ex)
            {
                MessageBox.Show("資料格式不正確：" + ex.Message, "提醒");
            }
            part.Grid.Refresh();
            return;
        }

        UpdateDetailRow(part, row, dlg.Values, inPlace: false);
    }

    /// <summary>逐筆顯示原地修改中：工具列、單頭清單停用（不能切換單頭、新增、查詢），狀態列提示</summary>
    private void RecordViewEditing(bool editing)
    {
        toolStrip.Enabled = !editing;
        if (listGrid != null) listGrid.Enabled = !editing && mode == Mode.Browse;
        const string hint = "修改明細：改完按「確定」存檔，Esc 取消";
        if (editing) lblMode.Text = hint;
        else if (lblMode.Text == hint) lblMode.Text = "";
    }

    /// <summary>
    /// 瀏覽中修改一筆明細：UPDATE 單身資料表（條件 = 原本的主鍵），存好重新載入單身。
    /// inPlace = 逐筆顯示原地修改（不跳「明細修改完成」，結果顯示在狀態列）；回傳 true = 存好了
    /// </summary>
    private bool UpdateDetailRow(DetailPart part, DataRow row, Dictionary<string, object> values, bool inPlace)
    {
        var gridDef = part.Def;
        var keys = gridDef.KeyColumns;
        bool saved = false;
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var cmd = Dialect.CreateCommand(conn);
            var list = values.ToList();
            for (int i = 0; i < list.Count; i++) Dialect.AddParam(cmd, $"p{i}", list[i].Value);
            cmd.CommandText = $"UPDATE {gridDef.FullTableName(Dialect)} SET {string.Join(", ", list.Select((v, i) => $"{Dialect.Quote(v.Key)} = {Dialect.Param($"p{i}")}"))} "
                            + "WHERE " + AddOriginalKeyCondition(cmd, row, keys);
            if (cmd.ExecuteNonQuery() == 0)
                MessageBox.Show("找不到原本的明細，可能已被其他人刪除。", "修改");
            else
            {
                Audit.Write(def.FormKey, gridDef.TableName, "修改明細",
                            Audit.KeyText(keys.Select(k => new KeyValuePair<string, object>(k.Column, row[k.Column]))), Audit.Changes(row, values));
                saved = true;
                if (!inPlace) MessageBox.Show("明細修改完成。", "修改");
                AfterSave(HasCurrent && HasKey ? CurrentKey() : null);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("修改失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        if (!saved && inPlace) return false;                // 原地修改失敗：留在修改中，不重新載入（保留輸入的內容）
        LoadDetail(part);
        if (saved && inPlace) lblMode.Text = "明細修改完成";
        return saved;
    }

    // ================= 單頭清單 =================

    /// <summary>點清單欄位標題排序的欄位與方向（重新查詢後照樣排）；null = 照查詢的順序</summary>
    private (string Column, SortOrder Direction)? listSort;

    /// <summary>
    /// 點清單的欄位標題排序，再點一次反過來：查詢結果本身照新的順序重排（清單第幾列 = 第幾筆，切換單頭、編輯視窗才對得上）。
    /// 輸入中、有還沒存的新增列時不排
    /// </summary>
    private void SetupListSort()
    {
        foreach (DataGridViewColumn col in listGrid.Columns)
            if (!string.IsNullOrEmpty(col.DataPropertyName)) col.SortMode = DataGridViewColumnSortMode.Programmatic;
        listGrid.ColumnHeaderMouseClick += (s, e) =>
        {
            if (e.Button != MouseButtons.Left || e.ColumnIndex < 0) return;
            var col = listGrid.Columns[e.ColumnIndex];
            if (col.SortMode != DataGridViewColumnSortMode.Programmatic || mode != Mode.Browse || !results.Columns.Contains(col.DataPropertyName)) return;
            if (results.Rows.Cast<DataRow>().Any(IsPendingRow)) return;
            var direction = listSort is { } now && now.Column == col.DataPropertyName && now.Direction == SortOrder.Ascending ? SortOrder.Descending : SortOrder.Ascending;
            listSort = (col.DataPropertyName, direction);
            SortResults();
            SyncList();
        };
    }

    /// <summary>查詢結果照 listSort 重排（換成新的 DataTable），目前這筆、開著的編輯視窗跟著同一筆資料</summary>
    private void SortResults()
    {
        if (listSort is not { } sort || !results.Columns.Contains(sort.Column)) return;
        var view = new DataView(results) { Sort = $"[{sort.Column}] {(sort.Direction == SortOrder.Descending ? "DESC" : "ASC")}" };
        var sorted = results.Clone();
        var map = new Dictionary<DataRow, DataRow>();
        foreach (DataRowView v in view)
        {
            sorted.ImportRow(v.Row);
            map[v.Row] = sorted.Rows[sorted.Rows.Count - 1];
        }
        DataRow currentRow = HasCurrent ? results.Rows[current] : null;
        results = sorted;
        if (currentRow != null && map.TryGetValue(currentRow, out var moved)) current = results.Rows.IndexOf(moved);
        foreach (var (_, cursor) in editWindows) cursor.Remap(map);
    }

    /// <summary>清單顯示查詢結果，並把目前這筆設為選取列</summary>
    private void SyncList()
    {
        if (listGrid == null) return;
        // 新的查詢結果：照使用者點過的欄位標題排序（有還沒存的新增列時不排）
        if (listSort != null && listGrid.DataSource != results && !results.Rows.Cast<DataRow>().Any(IsPendingRow)) SortResults();
        syncingList = true;
        try
        {
            if (listGrid.DataSource != results)
            {
                GridCells.FillEmptyFormulas(results, listDef.Columns, MasterValueOf);   // 公式欄位資料庫沒存值（例如 金額2 = 數量2 * 單價2）：讀進來就算出來顯示
                GridCells.HookFormulas(results, listDef.Columns);     // 直接新增的那一列：公式欄位跟著重算
                if (listDef.InlineEdit)
                {
                    listEditedRows.Clear();                           // 換了查詢結果：舊資料的修改不算了（換之前已經問過要不要存）
                    results.ColumnChanged -= OnListColumnChanged;
                    results.ColumnChanged += OnListColumnChanged;     // 清單上直接修改：記下改過的列
                }
                listGrid.DataSource = results;
                // 排序箭頭（換 DataSource 時 Grid 會清掉，要重新標）
                foreach (DataGridViewColumn c in listGrid.Columns)
                    if (c.SortMode == DataGridViewColumnSortMode.Programmatic)
                        c.HeaderCell.SortGlyphDirection = listSort is { } sort && c.DataPropertyName == sort.Column ? sort.Direction : SortOrder.None;
            }
            listGrid.AllowUserToAddRows = CanInsertInList;            // 查詢之後才有欄位可以新增
            // 使用者在清單上點選（含 Ctrl / Shift 多選）造成的切換：保留使用者選的列
            if (HasCurrent && current < listGrid.Rows.Count && listGrid.CurrentRow?.Index == current && listGrid.Rows[current].Selected) return;
            listGrid.ClearSelection();
            if (HasCurrent && current < listGrid.Rows.Count)
            {
                var firstVisible = listGrid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(c => c.Visible);
                if (firstVisible != null) listGrid.CurrentCell = listGrid.Rows[current].Cells[firstVisible.Index];
                listGrid.Rows[current].Selected = true;
            }
        }
        finally
        {
            syncingList = false;
        }
    }

    /// <summary>使用者在清單點選另一列：切換單頭（同首筆 / 上筆 / 下筆）</summary>
    private void OnListSelectionChanged()
    {
        if (syncingList || mode != Mode.Browse) return;
        int index = listGrid.CurrentRow?.Index ?? -1;
        if (index >= 0 && index < results.Rows.Count && index != current && !IsPendingRow(results.Rows[index])) MoveTo(index);
    }

    // ================= 單頭清單：直接新增 =================

    /// <summary>清單現在可以直接新增：後台勾了「允許直接新增」、有新增權限、瀏覽中，而且查詢過（有欄位）</summary>
    private bool CanInsertInList =>
        listDef?.AllowInsert == true && perm.Insert && !pickMode && !conditionMode && mode == Mode.Browse && results.Columns.Count > 0;

    /// <summary>清單上使用者正在輸入、還沒存進資料表的列</summary>
    private static bool IsPendingRow(DataRow row) => row.RowState is DataRowState.Added or DataRowState.Detached;

    /// <summary>
    /// 單頭清單「允許直接新增」：最下面的空白列可以輸入，已經存在的列不能改（修改還是用雙擊的編輯視窗）；
    /// 離開這一列時檢查必填，通過就 INSERT 到資料表，再用主鍵讀回來（自動編號、預設值、JOIN 欄位都帶出來）
    /// </summary>
    private void SetupListInsert()
    {
        listGrid.ReadOnly = false;
        foreach (DataGridViewColumn col in listGrid.Columns)
        {
            var c = listDef.Columns.FirstOrDefault(x => x.Column == col.DataPropertyName);
            if (c == null || c.IsJoin || c.IsIdentity || c.NoEntry || c.HasFormula) col.ReadOnly = true;
        }
        listGrid.CellBeginEdit += (s, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < listGrid.Rows.Count && listGrid.Rows[e.RowIndex].IsNewRow) return;
            if (ListRowView(e.RowIndex) is not { } v || !IsPendingRow(v.Row))
                if (!ListInlineEditable(listGrid.Columns[e.ColumnIndex].DataPropertyName)) e.Cancel = true;   // 已經存在的列：在清單上直接修改的欄位才能改
        };
        listGrid.RowValidating += (s, e) =>
        {
            if (e.RowIndex < listGrid.Rows.Count && listGrid.Rows[e.RowIndex].IsNewRow) return;      // 空白的新增列（沒輸入任何東西）
            if (ListRowView(e.RowIndex) is not { } view || !IsPendingRow(view.Row)) return;
            listGrid.EndEdit();
            var missing = MissingRequired(view.Row);
            if (missing.Count > 0)
            {
                MessageBox.Show($"請輸入：{string.Join("、", missing)}（不新增請按 Esc）", "新增");
                e.Cancel = true;
                return;
            }
            var row = view.Row;
            BeginInvoke(() => { InsertListRow(row); UpdateListEditButtons(); });   // 等 Grid 把這一列交給 DataTable 後再存
        };
        // 開始在新增列輸入：工具列的「確定」（馬上新增）、「取消」可以按
        listGrid.CurrentCellDirtyStateChanged += (s, e) => UpdateListEditButtons();
        listGrid.UserAddedRow += (s, e) => UpdateListEditButtons();
        // 開窗多選帶回好幾筆（每筆一列）：馬上全部新增
        GridCells.OnPickedRowsAdded(listGrid, () => BeginInvoke(() => InsertPendingListRows()));
    }

    /// <summary>新增列還沒填的必填欄位（顯示的標題）</summary>
    private List<string> MissingRequired(DataRow row) =>
        listDef.Columns.Where(c => c.Visible && !c.IsNullable && !c.IsIdentity && !c.IsJoin && !c.NoEntry
                                   && results.Columns.Contains(c.Column) && row[c.Column] == DBNull.Value)
                       .Select(c => c.Header ?? c.Column).ToList();

    /// <summary>
    /// 清單上還沒新增的列（開窗多選帶進來的、正在輸入的）全部 INSERT；必填沒填的停在那一列提醒，回傳 false
    /// </summary>
    private bool InsertPendingListRows()
    {
        if (listGrid == null || listDef?.AllowInsert != true) return true;
        try
        {
            listGrid.EndEdit();
            if (listGrid.BindingContext?[results] is CurrencyManager cm) cm.EndCurrentEdit();
        }
        catch (InvalidOperationException) { }
        foreach (var row in results.Rows.Cast<DataRow>().Where(IsPendingRow).ToList())
        {
            if (row.Table != results || !IsPendingRow(row)) continue;
            var missing = MissingRequired(row);
            if (missing.Count > 0)
            {
                MessageBox.Show($"請輸入：{string.Join("、", missing)}（不新增請按「取消」）", "新增");
                var gridRow = listGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.DataBoundItem is DataRowView v && v.Row == row);
                try
                {
                    if (gridRow != null) listGrid.CurrentCell = gridRow.Cells.Cast<DataGridViewCell>().FirstOrDefault(c => !c.ReadOnly && c.Visible);
                }
                catch (InvalidOperationException) { }
                UpdateListEditButtons();
                return false;
            }
            if (!InsertListRow(row))
            {
                UpdateListEditButtons();
                return false;
            }
        }
        UpdateListEditButtons();
        return true;
    }

    // ================= 單頭清單：在清單上直接修改 =================

    /// <summary>單頭清單可以在格子裡直接修改的欄位（SetupListInlineEdit 決定）</summary>
    private HashSet<string> listInlineColumns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>現在可以在清單上直接修改：後台勾了「在清單上直接修改」、有修改權限、畫面有主鍵、瀏覽中（不是選取視窗、查詢條件畫面）</summary>
    private bool ListInlineEnabled =>
        listDef?.InlineEdit == true && listInlineColumns.Count > 0 && perm.Modify && HasKey && !pickMode && !conditionMode && mode == Mode.Browse;

    private bool ListInlineEditable(string column) => ListInlineEnabled && column != null && listInlineColumns.Contains(column);

    /// <summary>
    /// 單頭清單「在清單上直接修改」：單頭資料表的欄位（主鍵、自動編號、JOIN、公式、只顯示的欄位除外；有設「可修改的欄位」就只開放那幾個）
    /// 淡黃底，可以直接在格子裡改；離開那一列時把改過的欄位用主鍵 UPDATE 回單頭資料表，再重讀那一筆
    /// </summary>
    private void SetupListInlineEdit()
    {
        var only = (listDef.InlineEditColumns ?? "").Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keys = def.MasterKeys.Select(k => k.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        listInlineColumns = listDef.Columns
            .Where(c => !c.IsJoin && !c.IsIdentity && !c.NoEntry && !c.HasFormula && !c.ScreenOnly && !c.IsCustom && !c.FromListSql
                        && !(c.DataType?.ToLowerInvariant() is "timestamp" or "rowversion")      // 資料庫自己維護的版本戳記（例如 SSMA_TimeStamp）不能寫
                        && !c.Column.Equals("SSMA_TimeStamp", StringComparison.OrdinalIgnoreCase)
                        && !keys.Contains(c.Column) && (only.Count == 0 || only.Contains(c.Column)))
            .Select(c => c.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (listInlineColumns.Count == 0) return;
        listGrid.ReadOnly = false;
        bool canModify = perm.Modify && HasKey;
        foreach (DataGridViewColumn col in listGrid.Columns)
        {
            bool inline = listInlineColumns.Contains(col.DataPropertyName);
            if (!listDef.AllowInsert) col.ReadOnly = !inline;          // 有「允許直接新增」時，新增列的欄位由 SetupListInsert 決定
            else if (inline) col.ReadOnly = false;
            if (inline && canModify) col.DefaultCellStyle.BackColor = Color.LightYellow;
        }
        listGrid.CellBeginEdit += (s, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (e.RowIndex < listGrid.Rows.Count && listGrid.Rows[e.RowIndex].IsNewRow) return;     // 新增列交給「允許直接新增」
            if (ListRowView(e.RowIndex) is { } pending && IsPendingRow(pending.Row)) return;
            string column = listGrid.Columns[e.ColumnIndex].DataPropertyName;
            if (!ListInlineEditable(column)) { e.Cancel = true; return; }
            if (results.Columns.Contains(column)) results.Columns[column].ReadOnly = false;   // 查詢帶回來的欄位可能是唯讀的
        };
        // 雙擊可以修改的格子：開始編輯（整列選取的清單單擊只會選列）
        listGrid.CellDoubleClick += (s, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && ListInlineEditable(listGrid.Columns[e.ColumnIndex].DataPropertyName))
                listGrid.BeginEdit(true);
        };
        // 勾選框、下拉選單一選就送出（不用等離開格子）
        listGrid.CurrentCellDirtyStateChanged += (s, e) =>
        {
            if (listGrid.IsCurrentCellDirty && listGrid.CurrentCell?.OwningColumn is DataGridViewCheckBoxColumn or DataGridViewComboBoxColumn
                && ListInlineEditable(listGrid.CurrentCell.OwningColumn.DataPropertyName))
                listGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        // 離開那一列：改過的欄位存回資料表
        listGrid.RowValidated += (s, e) =>
        {
            if (ListRowView(e.RowIndex) is not { } view || !listEditedRows.Contains(view.Row)) return;
            var row = view.Row;
            BeginInvoke(() => { SaveListInlineRow(row); UpdateListEditButtons(); });   // 等 Grid 把這一列交給 DataTable 後再存
        };
        // 關閉畫面前：有還沒存的修改，問要不要存
        FormClosing += (s, e) => { if (!ConfirmListEdits("關閉畫面")) e.Cancel = true; };
    }

    /// <summary>使用者在清單上直接改過、還沒存的列</summary>
    private readonly HashSet<DataRow> listEditedRows = new();

    /// <summary>重讀資料時改到清單的值（不是使用者改的，不算修改）</summary>
    private bool listLoading;

    /// <summary>
    /// 清單資料的值改了：使用者在格子裡改的、開窗選取帶回來的都算（重讀資料時不算）。
    /// 在 SyncList 換資料時掛上，記下改過的列，工具列的「確定」「取消」就可以按
    /// </summary>
    private void OnListColumnChanged(object sender, DataColumnChangeEventArgs e)
    {
        if (listLoading || e.Row.Table != results || IsPendingRow(e.Row) || !listInlineColumns.Contains(e.Column.ColumnName)) return;
        if (listEditedRows.Add(e.Row)) UpdateListEditButtons();
        // 馬上存：等這一輪處理完（開窗一次帶回好幾個欄位、Grid 把值交給資料表）再存，同一列只排一次
        var row = e.Row;
        if (!listSaveQueued.Add(row)) return;
        BeginInvoke(() =>
        {
            listSaveQueued.Remove(row);
            if (!listEditedRows.Contains(row) || row.Table != results) return;
            try
            {
                if (listGrid.IsCurrentCellInEditMode) listGrid.EndEdit();
                if (listGrid.BindingContext?[results] is CurrencyManager cm) cm.EndCurrentEdit();   // 結束這一列的編輯，值才會變成目前的值
            }
            catch (InvalidOperationException) { return; }          // 格子的值不合法：等使用者改好
            SaveListInlineRow(row);
            UpdateListEditButtons();
        });
    }

    /// <summary>已經排了「馬上存」的列</summary>
    private readonly HashSet<DataRow> listSaveQueued = new();

    /// <summary>瀏覽中有還沒存的清單修改：「確定」存檔、「取消」放棄</summary>
    private void UpdateListEditButtons()
    {
        if (mode == Mode.Browse) btnOk.Enabled = btnCancel.Enabled = HasUnsavedListChanges;
    }

    /// <summary>清單上有還沒存的修改，或正在輸入、還沒新增的列</summary>
    private bool HasUnsavedListChanges =>
        listEditedRows.Count > 0
        || listDef?.AllowInsert == true && listGrid != null
           && (listGrid.CurrentRow is { } current && (current.IsNewRow && listGrid.IsCurrentRowDirty
                                                       || ListRowView(current.Index) is { } v && IsPendingRow(v.Row))   // 正在輸入的列（還沒加進資料表）
               || results.Rows.Cast<DataRow>().Any(IsPendingRow));

    /// <summary>「確定」：正在輸入的新增列馬上新增（離開那一列 → 檢查必填 → INSERT）</summary>
    private void CommitListInsert()
    {
        try
        {
            listGrid.EndEdit();
            listGrid.CurrentCell = null;                   // 離開那一列：觸發新增（必填沒填會提醒，留在那一列）
        }
        catch (InvalidOperationException) { }
        // 其他還沒新增的列（開窗多選帶進來的）也一起新增；正在輸入那一列沒通過必填時先不動
        if (listGrid.CurrentCell == null) BeginInvoke(() => InsertPendingListRows());
        UpdateListEditButtons();
    }

    /// <summary>「確定」：清單上直接改過的每一列都存回資料表</summary>
    private bool SaveListInlineEdits()
    {
        listGrid.EndEdit();
        if (listGrid.BindingContext?[results] is CurrencyManager cm) cm.EndCurrentEdit();
        bool ok = true;
        foreach (var row in listEditedRows.ToList()) ok &= SaveListInlineRow(row);
        UpdateListEditButtons();
        return ok;
    }

    /// <summary>「取消」：清單上直接改過、還沒存的列都還原成原本的值</summary>
    private void DiscardListInlineEdits()
    {
        listGrid.CancelEdit();
        listGrid.EndEdit();
        listLoading = true;
        try
        {
            foreach (var row in listEditedRows) if (row.RowState == DataRowState.Modified) row.RejectChanges();
            foreach (var row in results.Rows.Cast<DataRow>().Where(IsPendingRow).ToList()) results.Rows.Remove(row);   // 還沒新增的列不要了
        }
        finally { listLoading = false; }
        listEditedRows.Clear();
        UpdateListEditButtons();
        listGrid.Invalidate();
    }

    /// <summary>有還沒存的清單修改時問要不要存（是 = 存、否 = 放棄、取消 = 不做 what）；可以繼續回傳 true</summary>
    private bool ConfirmListEdits(string what)
    {
        if (listGrid == null || listDef == null || listDef.InlineEdit != true && !listDef.AllowInsert) return true;
        if (listGrid.IsCurrentCellInEditMode) listGrid.EndEdit();
        if (listGrid.BindingContext?[results] is CurrencyManager cm) cm.EndCurrentEdit();
        int pending = listDef.AllowInsert ? results.Rows.Cast<DataRow>().Count(IsPendingRow) : 0;   // 還沒新增的列（開窗多選帶進來的）
        if (listEditedRows.Count == 0 && pending == 0) return true;
        string changes = string.Join("、", new[] { listEditedRows.Count > 0 ? $"{listEditedRows.Count} 筆修改" : null,
                                                   pending > 0 ? $"{pending} 筆新增" : null }.Where(x => x != null));
        var answer = MessageBox.Show(this, $"清單上有 {changes} 還沒存檔，要先存檔嗎？\n\n是 = 存檔後{what}　否 = 不存檔　取消 = 不要{what}",
                                     "還沒存檔", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.Yes) return SaveListInlineEdits() & InsertPendingListRows();
        DiscardListInlineEdits();
        return true;
    }

    /// <summary>把清單上改過的一列存回單頭資料表（只寫改過、可以直接修改的欄位），存好重讀那一筆；失敗時還原這一列，回傳 false</summary>
    private bool SaveListInlineRow(DataRow row)
    {
        if (!listEditedRows.Remove(row) || row.Table != results || row.RowState != DataRowState.Modified) return true;
        var changed = listInlineColumns.Where(c => results.Columns.Contains(c)
                                                   && !Equals(row[c, DataRowVersion.Original], row[c, DataRowVersion.Current])).ToList();
        if (changed.Count == 0) { row.AcceptChanges(); return true; }
        var key = def.MasterKeys.ToDictionary(k => k.Column, k => row[k.Column, DataRowVersion.Original]);
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var cmd = Dialect.CreateCommand(conn);
            var sets = changed.Select((c, i) =>
            {
                Dialect.AddParam(cmd, $"p{i}", row[c] ?? DBNull.Value);
                return $"{Dialect.Quote(c)} = {Dialect.Param($"p{i}")}";
            }).ToList();
            cmd.CommandText = $"UPDATE {def.FullTableName} SET {string.Join(", ", sets)} WHERE " + AddKeyCondition(cmd, key);
            int n = cmd.ExecuteNonQuery();
            if (n != 1) throw new InvalidOperationException(n == 0 ? "找不到這一筆（可能已被其他人刪除）。" : $"主鍵對到 {n} 筆，沒有存檔，請檢查畫面的主鍵設定。");
            Audit.Write(def.FormKey, def.TableName, "修改", Audit.KeyText(key), "清單直接修改：" + string.Join("、", changed));
        }
        catch (Exception ex)
        {
            MessageBox.Show("存檔失敗，這一列的修改已還原：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            row.RejectChanges();
            return false;
        }
        row.AcceptChanges();
        int index = results.Rows.IndexOf(row);
        if (index >= 0) RefreshRows(new[] { index });           // 讀回資料庫的值（觸發器、預設值、JOIN 欄位跟著更新）
        return true;
    }

    /// <summary>
    /// 清單第 index 列對應的資料；沒有（空白的新增列、重新查詢換了資料後 Grid 還在驗證舊的列）時回傳 null。
    /// 不用 DataGridViewRow.DataBoundItem：列數跟資料對不上時它會丟 IndexOutOfRangeException
    /// </summary>
    private DataRowView ListRowView(int index)
    {
        if (listGrid.DataSource != results) return null;
        var view = results.DefaultView;
        return index >= 0 && index < view.Count ? view[index] : null;
    }

    /// <summary>把清單上新輸入的一列 INSERT 到資料表；失敗時把輸入的值放回清單，讓使用者修正</summary>
    private bool InsertListRow(DataRow row)
    {
        if (row.Table != results || !IsPendingRow(row)) return true;
        var values = listDef.Columns
            .Where(c => !c.IsJoin && !c.IsIdentity && !c.NoEntry && results.Columns.Contains(c.Column) && row[c.Column] != DBNull.Value)
            .ToDictionary(c => c.Column, c => row[c.Column]);
        if (values.Count == 0)
        {
            results.Rows.Remove(row);                           // 什麼都沒輸入的空白列（例如開窗後沒選）：不新增，直接拿掉
            return true;
        }
        var typed = row.ItemArray;
        results.Rows.Remove(row);
        if (InsertValues(values, notify: false)) return true;
        var back = results.NewRow();
        back.ItemArray = typed;
        results.Rows.Add(back);                                 // 還是「未存檔」的列，改好離開這一列會再存一次
        listGrid.CurrentCell = listGrid.Rows[results.Rows.IndexOf(back)].Cells.Cast<DataGridViewCell>().FirstOrDefault(c => !c.ReadOnly && c.Visible);
        return false;
    }

    /// <summary>清單上選取的列（由上到下）；沒有清單時是空的</summary>
    private List<int> SelectedRowIndexes() =>
        listGrid == null ? new List<int>()
        : listGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).Where(i => i >= 0 && i < results.Rows.Count).OrderBy(i => i).ToList();

    /// <summary>清單的右鍵選單：刪除、生效、取消生效選取的資料（可多選）；Delete 鍵也可以刪除</summary>
    private void SetupListBatchMenu()
    {
        var menu = new ContextMenuStrip();
        var miDelete = new ToolStripMenuItem("刪除選取的資料") { ShortcutKeyDisplayString = "Delete" };
        var miEffective = new ToolStripMenuItem("生效");
        var miUneffective = new ToolStripMenuItem("取消生效");
        var miSelectAll = new ToolStripMenuItem("全選") { ShortcutKeyDisplayString = "Ctrl+A" };
        var miExport = new ToolStripMenuItem("輸出到 Excel（CSV）…");
        var miOpen = new ToolStripMenuItem("開啟選取的資料") { ShortcutKeyDisplayString = "Enter" };
        menu.Items.Add(miOpen);
        menu.Items.Add(new ToolStripSeparator());
        miOpen.Click += (s, e) => OpenEditWindows(SelectedRowIndexes());
        menu.Items.AddRange(new ToolStripItem[] { miDelete, new ToolStripSeparator(), miEffective, miUneffective, new ToolStripSeparator(), miExport, miSelectAll });
        // 工具列也放一個「輸出」（有輸出權限才看得到）
        var btnExport = new ToolStripButton("輸出") { DisplayStyle = ToolStripItemDisplayStyle.Text, AutoSize = false, Size = new Size(64, 28),
                                                     ToolTipText = "把清單匯出成 CSV（Excel 可以直接開）；清單選了多筆時只匯出選取的", Visible = perm.Export };
        btnExport.Click += (s, e) => ExportList();
        toolStrip.Items.Insert(toolStrip.Items.IndexOf(sepExit), btnExport);
        menu.Opening += (s, e) =>
        {
            int n = SelectedRowIndexes().Count;
            bool canEdit = mode == Mode.Browse && HasKey && n > 0;
            bool effective = !string.IsNullOrWhiteSpace(listDef.EffectiveColumn);
            miDelete.Text = n > 1 ? $"刪除選取的 {n} 筆資料" : "刪除選取的資料";
            miEffective.Text = n > 1 ? $"選取的 {n} 筆生效" : "生效";
            miUneffective.Text = n > 1 ? $"選取的 {n} 筆取消生效" : "取消生效";
            miDelete.Enabled = canEdit && perm.Delete;
            miEffective.Visible = miUneffective.Visible = effective;
            miEffective.Enabled = miUneffective.Enabled = canEdit && perm.Approve;
            miExport.Visible = perm.Export;
            miOpen.Text = n > 1 ? $"開啟選取的 {n} 筆（每筆一個視窗）" : "開啟選取的資料";
            miOpen.Enabled = mode == Mode.Browse && n > 0;
            miExport.Enabled = mode == Mode.Browse && results.Rows.Count > 0;
            miExport.Text = n > 1 ? $"輸出選取的 {n} 筆到 Excel（CSV）…" : "輸出到 Excel（CSV）…";
            miSelectAll.Enabled = mode == Mode.Browse && results.Rows.Count > 0;
        };
        miDelete.Click += (s, e) => DeleteSelectedRows();
        miEffective.Click += (s, e) => SetEffectiveSelected(true);
        miUneffective.Click += (s, e) => SetEffectiveSelected(false);
        miSelectAll.Click += (s, e) => listGrid.SelectAll();
        miExport.Click += (s, e) => ExportList();
        listGrid.ContextMenuStrip = menu;
        // 右鍵點在沒選取的列上：改成只選那一列（跟檔案總管一樣）；點在已選取的列上保留多選
        listGrid.CellMouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || listGrid.Rows[e.RowIndex].Selected) return;
            listGrid.ClearSelection();
            listGrid.CurrentCell = listGrid[Math.Max(0, e.ColumnIndex), e.RowIndex];
            listGrid.Rows[e.RowIndex].Selected = true;
        };
        listGrid.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Delete && mode == Mode.Browse && HasKey && perm.Delete)
            {
                e.Handled = true;
                DeleteSelectedRows();
            }
        };
    }

    /// <summary>
    /// 輸出：把清單匯出成 CSV（UTF-8 含 BOM，Excel 直接開中文不會亂碼），欄位、標題、格式跟清單上看到的一樣；
    /// 選了多筆時只匯出選取的，否則匯出全部查詢結果
    /// </summary>
    private void ExportList()
    {
        if (!perm.Export || results.Rows.Count == 0) return;
        var rows = SelectedRowIndexes();
        if (rows.Count <= 1) rows = Enumerable.Range(0, Math.Min(results.Rows.Count, listGrid.Rows.Count)).ToList();
        using var dlg = new SaveFileDialog { Filter = "CSV（Excel 可開）(*.csv)|*.csv", FileName = $"{def.Title}_{DateTime.Now:yyyyMMdd_HHmm}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var columns = listGrid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c is not DataGridViewButtonColumn)     // 自訂按鈕欄位不用輸出
                              .OrderBy(c => c.DisplayIndex).ToList();
        static string Cell(object v) => "\"" + Convert.ToString(v)?.Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(",", columns.Select(c => Cell(c.HeaderText))));
        foreach (int r in rows)
            sb.AppendLine(string.Join(",", columns.Select(c => Cell(listGrid.Rows[r].Cells[c.Index].FormattedValue))));
        try
        {
            File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
        }
        catch (Exception ex)
        {
            MessageBox.Show("輸出失敗（檔案是不是正在 Excel 開著？）：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Audit.Write(def.FormKey, def.TableName, "輸出", null, $"{rows.Count} 筆 → {Path.GetFileName(dlg.FileName)}");
        MessageBox.Show($"已輸出 {rows.Count} 筆到 {dlg.FileName}", "輸出");
    }

    /// <summary>刪除清單上選取的資料（可多筆；有單身時連同明細），全部在同一個交易裡</summary>
    private void DeleteSelectedRows()
    {
        var rows = SelectedRowIndexes();
        if (rows.Count == 0 || !HasKey) return;
        // 已生效的資料不能刪除（要先取消生效）
        int locked = rows.Count(IsEffectiveRow);
        if (locked > 0)
        {
            MessageBox.Show((rows.Count > 1 ? $"選取的資料有 {locked} 筆已經生效" : "這筆資料已經生效") + "，不能刪除；要刪除請先取消生效。", "刪除",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        bool withDetail = details.Any(p => p.Def.Links.Count > 0);
        string what = rows.Count > 1 ? $"選取的 {rows.Count} 筆資料" : "這筆資料";
        if (MessageBox.Show($"確定要刪除{what}{(withDetail ? "（連同單身明細）" : "")}嗎？", "刪除",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        int deleted = 0;
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();             // 任何一筆失敗就全部不變
            using var cmd = Dialect.CreateCommand(conn);
            cmd.Transaction = tran;
            foreach (int row in rows)
            {
                foreach (var part in details.Where(p => p.Def.Links.Count > 0))
                {
                    cmd.Parameters.Clear();
                    cmd.CommandText = $"DELETE FROM {part.Def.FullTableName(Dialect)} WHERE " + AddDetailCondition(cmd, part, row: row);
                    cmd.ExecuteNonQuery();
                }
                cmd.Parameters.Clear();
                cmd.CommandText = $"DELETE FROM {def.FullTableName} WHERE " + AddKeyCondition(cmd, KeyOf(row));
                deleted += cmd.ExecuteNonQuery();
            }
            tran.Commit();
            Audit.Write(def.FormKey, def.TableName, "刪除", string.Join(" ; ", rows.Select(r => Audit.KeyText(KeyOf(r)))), $"批次刪除 {rows.Count} 筆");
        }
        catch (Exception ex)
        {
            MessageBox.Show("刪除失敗（已全部還原）：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        // 從查詢結果拿掉（由下往上刪，前面的索引才不會跑掉），改顯示原本位置的下一筆
        foreach (int row in rows.OrderByDescending(r => r)) results.Rows.RemoveAt(row);
        current = results.Rows.Count == 0 ? -1 : Math.Min(rows[0], results.Rows.Count - 1);
        listGrid.ClearSelection();
        ShowCurrent();
        SetMode(Mode.Browse);
        MessageBox.Show(deleted == rows.Count ? $"已刪除 {deleted} 筆。" : $"已刪除 {deleted} 筆（有 {rows.Count - deleted} 筆找不到，可能已被其他人刪除）。", "刪除");
        AfterSave(null);
    }

    /// <summary>單頭清單設定的核准人欄位（資料表裡要有這個欄位，跟生效欄位同一欄就不用另外寫）；null = 不使用</summary>
    private string EffectiveUserColumn =>
        listDef?.EffectiveUserColumn is { Length: > 0 } c && TableHas(c)
        && !c.Equals(listDef.EffectiveColumn ?? "", StringComparison.OrdinalIgnoreCase) ? c : null;

    /// <summary>核准人欄位要寫的值：生效 = 登入帳號，取消生效 = NULL</summary>
    private static object EffectiveUserValue(bool effective) =>
        effective ? SysContext.User?.UserId ?? Environment.UserName : DBNull.Value;

    /// <summary>查詢結果的這一列已經生效（單頭清單有設定生效欄位、且值是生效）</summary>
    private bool IsEffectiveRow(int row)
    {
        string column = listDef?.EffectiveColumn;
        return !string.IsNullOrWhiteSpace(column) && results != null && row >= 0 && row < results.Rows.Count
            && results.Columns.Contains(column) && GridDefinition.IsEffectiveValue(results.Rows[row][column]);
    }

    /// <summary>清單上選取的資料一起生效（寫入核准人帳號 / 1，有核准日就寫入現在時間）或取消生效（清空 / 0）</summary>
    private void SetEffectiveSelected(bool effective)
    {
        var rows = SelectedRowIndexes();
        string column = listDef.EffectiveColumn;
        if (rows.Count == 0 || !HasKey || string.IsNullOrWhiteSpace(column)) return;
        bool withDate = TableHas(column + "日");                 // 有「核准日」之類的欄位就一起寫入現在時間 / 清空
        string userColumn = EffectiveUserColumn;                  // 有設定核准人欄位就一起寫入登入帳號 / 清空
        try
        {
            using var conn = Dialect.Open(def.ConnectionString);
            using var tran = conn.BeginTransaction();
            using var cmd = Dialect.CreateCommand(conn);
            cmd.Transaction = tran;
            foreach (int row in rows)
            {
                cmd.Parameters.Clear();
                Dialect.AddParam(cmd, "v", GridDefinition.EffectiveValueFor(
                    results.Columns.Contains(column) ? results.Columns[column].DataType : typeof(int), effective));
                string set = $"{Dialect.Quote(column)} = {Dialect.Param("v")}";
                if (withDate)
                {
                    Dialect.AddParam(cmd, "d", effective ? DateTime.Now : DBNull.Value);
                    set += $", {Dialect.Quote(column + "日")} = {Dialect.Param("d")}";
                }
                if (userColumn != null)
                {
                    Dialect.AddParam(cmd, "u", EffectiveUserValue(effective));
                    set += $", {Dialect.Quote(userColumn)} = {Dialect.Param("u")}";
                }
                cmd.CommandText = $"UPDATE {def.FullTableName} SET {set} WHERE " + AddKeyCondition(cmd, KeyOf(row));
                cmd.ExecuteNonQuery();
            }
            tran.Commit();
            Audit.Write(def.FormKey, def.TableName, effective ? "生效" : "取消生效", string.Join(" ; ", rows.Select(r => Audit.KeyText(KeyOf(r)))), $"批次 {rows.Count} 筆");
        }
        catch (Exception ex)
        {
            MessageBox.Show((effective ? "生效" : "取消生效") + "失敗（已全部還原）：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        RefreshRows(rows);
        MessageBox.Show($"已{(effective ? "生效" : "取消生效")} {rows.Count} 筆。", Text);
    }

    /// <summary>用主鍵重讀查詢結果裡的這幾筆（批次處理後清單顯示最新的值），選取的列維持不變</summary>
    private void RefreshRows(IEnumerable<int> rows)
    {
        bool wasLoading = listLoading;
        listLoading = true;                                // 重讀的值不算使用者在清單上的修改
        try
        {
            foreach (int row in rows)
            {
                DataRow fresh = LoadRowByKey(KeyOf(row), results.Rows[row]);
                if (fresh == null) continue;
                CopyFreshValues(results.Rows[row], fresh);
                // 重讀的值就是資料庫的值（不算修改）；清單上還沒存的修改不動
                if (results.Rows[row].RowState == DataRowState.Modified && !listEditedRows.Contains(results.Rows[row])) results.Rows[row].AcceptChanges();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("重新讀取資料失敗：" + ex.Message, "提醒");
        }
        finally { listLoading = wasLoading; }
        LoadDetail();
    }

    private Control CreateInput(FieldDefinition f) => InputHelper.CreateInput(f, def.ConnectionString);

    private object GetValue(FieldDefinition f) => InputHelper.GetValue(f, inputs[f]);

    private void SetValue(FieldDefinition f, object value) => InputHelper.SetValue(inputs[f], value);
}
