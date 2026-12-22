namespace FormBuilder;

/// <summary>
/// 後台設計視窗：連線資料庫 → 選資料表 → 把欄位拖到畫面上 → 存成畫面定義檔（JSON）給使用者使用
/// </summary>
public partial class DesignerForm : Form, IPickerHost, IPrintTemplateHost
{
    // 屬性面板「開窗畫面」的設定視窗：回傳值可以填進畫面上的欄位，相對路徑以目前畫面的資料夾為準
    // 文字標籤也可以接回傳值（例如帶回姓名顯示在標籤上）
    IEnumerable<string> IPickerHost.PickerLocalColumns => def.Fields.Select(f => f.Column);
    string IPickerHost.PickerFolder => ButtonRunner.FolderOf(currentFilePath);
    // 傳入參數的 @名稱：畫面上的欄位（含文字標籤），再來是目前這筆資料（單頭清單的欄位）
    IEnumerable<string> IPickerHost.ParamColumns => def.Fields.Select(f => f.Column)
        .Concat(def.Grids.Where(g => g.IsMasterList).SelectMany(g => g.Columns).Select(c => c.Column));
    void IPickerHost.PickerChanged() => propertyGrid.Refresh();
    string IPickerHost.PickerConnectionString => def.ConnectionString;

    private FormDefinition def = new();
    private List<ColumnInfo> defTableColumns = new();      // 畫面所屬資料表的全部欄位（用來提醒漏放的必填欄位）
    private string _currentFilePath;
    /// <summary>目前編輯的畫面定義檔；改變時視窗標題會跟著顯示檔名</summary>
    private string currentFilePath
    {
        get => _currentFilePath;
        set
        {
            _currentFilePath = value;
            Text = string.IsNullOrEmpty(value)
                ? "畫面設計（後台）－ 新畫面"
                : $"畫面設計（後台）－ {Path.GetFileName(value)}";
        }
    }
    /// <summary>上次開啟、新增或存檔時的畫面定義（JSON）；關閉時跟目前的比，不一樣就提醒存檔</summary>
    private string savedJson;
    /// <summary>目前選取的元件（欄位或單身 Grid；可多選：滑鼠圈選，或按住 Ctrl 點選）</summary>
    private readonly List<DesignBox> selection = new();
    /// <summary>拖曳移動時，每個被選元件按下滑鼠當下的位置；null = 沒有在移動</summary>
    private Dictionary<DesignBox, Point> dragStarts;

    // 左邊樹狀清單目前選到的資料表
    private string browsingSchema;
    private string browsingTable;
    private List<ColumnInfo> browsingColumns = new();
    /// <summary>已讀過的資料表欄位，key = schema.table，避免每次展開都重查資料庫</summary>
    private readonly Dictionary<string, List<ColumnInfo>> columnCache = new();
    private const string LoadingNodeText = "載入中…";

    private string connectionString;                       // 由「資料庫連線設定」視窗組成
    private DbKind databaseType;                           // 連線的資料庫類型（SQL Server / Oracle / MySQL）
    private List<(string Schema, string Name)> allTables = new();
    /// <summary>左側「篩選欄位」：輸入欄位名稱（或說明），只列出有這個欄位的資料表，展開後只列符合的欄位</summary>
    private readonly TextBox txtColumnFilter = new() { Dock = DockStyle.Top, PlaceholderText = "篩選欄位（欄位名稱或說明，Esc 清除）" };
    private readonly System.Windows.Forms.Timer columnFilterTimer = new() { Interval = 350 };
    /// <summary>所有資料表的欄位名稱（含說明），第一次篩選欄位時才讀；換連線時清掉</summary>
    private Dictionary<string, List<string>> allColumnNames;
    /// <summary>篩選欄位時最多自動展開幾個資料表（每個要查一次資料庫，太多會慢）</summary>
    private const int AutoExpandLimit = 30;

    /// <summary>
    /// 從選單的資料夾按右鍵「新增表單」開的設計視窗：發布成功時呼叫（代號、名稱），把畫面放進那個資料夾；
    /// 回傳放進的資料夾名稱（沒放 = null，例如已經在選單上了）
    /// </summary>
    public Func<string, string, string> PlaceInMenu { get; set; }

    public DesignerForm()
    {
        InitializeComponent();
        /*
         * HookListSqlEditor() 在做什麼
            屬性面板上「清單 SQL」的「…」按鈕是 ListSqlEditor（一個 UITypeEditor）。
            它是 PropertyGrid 建立的，拿不到「是哪一個畫面設計視窗在用它」，所以只能透過兩個 static 屬性（ListSqlDialog.cs:114）取得資料：

            ListSqlEditor.Generate：自動產生 SQL，用的是這個視窗的 def。
            ListSqlEditor.ReadColumns：執行 SQL 取欄位，用的是這個視窗的 connectionString。

            HookListSqlEditor() 就是把這兩個 static 指到目前這個 DesignerForm 的方法上。

            為什麼兩行都需要

            第 62 行（建構時呼叫一次）：視窗一建立就先設好，不必等到視窗被啟用，「…」才有東西可用。
            第 63 行（Activated +=）：static 只有一份，全程式共用。如果同時開了兩個畫面設計
                    （例如「客戶訂單」和「客戶報價單」），後開的會蓋掉先開的。這時切回先開的視窗按「…」，
                    產生的 SQL 和讀欄位用的連線，都會是另一個畫面的。

                    所以每次切到某個畫面設計視窗（Activated 事件），就重新把 static 指回這個視窗，「…」
                    用的永遠是目前作用中的畫面。這也是方法說明裡「有好幾個畫面設計開著時用目前作用中的」的意思。

            簡單說：第 39 行是初始設定，第 40 行是多視窗切換時把共用的 static 改回自己。只開一個畫面設計時，
                    有沒有第 40 行都一樣；同時開兩個以上，它才有作用。
         */
        HookListSqlEditor();
        Activated += (s, e) => HookListSqlEditor();

        // ---- 工具列（按鈕在 Designer.cs；對齊按鈕由 AlignHelper 加在後面）----
        btnNewForm.Click += (s, e) => { if (ConfirmClose()) NewForm(); };
        btnOpen.Click += (s, e) => { if (ConfirmClose()) OpenForm(); };
        FormClosing += (s, e) =>
        {
            if (e.Cancel) return;
            if (!ConfirmClose()) e.Cancel = true;
        };
        btnSave.Click += (s, e) => SaveForm(false);
        btnSaveAs.Click += (s, e) => SaveForm(true);
        // 「檔案」選單：發布到系統資料庫（登入後才有）
        var miPublish = new ToolStripMenuItem("發布到系統…") { Enabled = SysContext.Active, ToolTipText = "把這個畫面（和它用到的列印樣板）發布到系統資料庫，使用者才看得到" };
        var miOpenPublished = new ToolStripMenuItem("開啟已發布的畫面…") { Enabled = SysContext.Active };
        if (!SysContext.Active) miPublish.ToolTipText = miOpenPublished.ToolTipText = "從 ERP Studio 主選單（系統管理 → 畫面設計）開啟時才能用";
        miPublish.Click += (s, e) => Publish();
        miOpenPublished.Click += (s, e) => OpenPublished();
        // 「儲存並發布」放在存檔旁邊，存檔後直接發布（同「發布到系統」）
        var miSavePublish = new ToolStripMenuItem("儲存並發布")
        {
            Enabled = SysContext.Active,
            ShortcutKeys = Keys.Control | Keys.Shift | Keys.P,
            ToolTipText = SysContext.Active ? "存檔後直接發布到系統資料庫，使用者馬上看得到最新版" : miPublish.ToolTipText,
        };
        miSavePublish.Click += (s, e) => Publish();
        btnFileMenu.DropDownItems.Insert(btnFileMenu.DropDownItems.IndexOf(btnSaveAs) + 1, miSavePublish);
        btnFileMenu.DropDownItems.Add(new ToolStripSeparator());
        btnFileMenu.DropDownItems.Add(miOpenPublished);
        btnFileMenu.DropDownItems.Add(miPublish);
        btnRemove.Click += (s, e) => RemoveSelectedField();
        btnAddAll.Click += (s, e) => AddAllColumns();
        btnGridColumns.Click += (s, e) => EditGridColumns(canvas.Controls.OfType<GridBox>().FirstOrDefault());
        btnPreview.Click += (s, e) => Preview();
        btnPreviewDebug.Click += (s, e) => Preview(debug: true);
        // 「編輯」選單：移除 / 加入欄位之後，接著是水平、垂直、大小的對齊子選單
        AlignHelper.AddAlignMenu(btnEditMenu.DropDownItems, () => selection.ToList(), () => { propertyGrid.Refresh(); ApplyCanvasSize(); });
        toolStrip.Items.Add(new ToolStripLabel("拖曳時靠近其他欄位會自動貼齊（按住 Alt 不貼齊）") { ForeColor = SystemColors.GrayText });

        // 畫面底色：編輯選單，或在畫面空白處按右鍵（也可以在屬性面板的「背景色」改）
        var backColorMenu = new ToolStripMenuItem("畫面背景色");
        backColorMenu.DropDownItems.Add("選擇顏色…", null, (s, e) => PickBackColor());
        backColorMenu.DropDownItems.Add("還原預設（灰色）", null, (s, e) => SetCanvasBackColor(Color.Empty));
        btnEditMenu.DropDownItems.Add(new ToolStripSeparator());
        btnEditMenu.DropDownItems.Add(backColorMenu);
        // 單頭 JOIN：把其他資料表的欄位拖到畫面上時設定；之後要改關聯條件用這裡
        btnEditMenu.DropDownItems.Add("單頭 JOIN 關聯條件…", null, (s, e) => EditMasterJoin());
        var canvasMenu = new ContextMenuStrip();
        canvasMenu.Items.Add("畫面背景色：選擇顏色…", null, (s, e) => PickBackColor());
        canvasMenu.Items.Add("畫面背景色：還原預設（灰色）", null, (s, e) => SetCanvasBackColor(Color.Empty));
        canvas.MouseUp += (s, e) =>
        {
            if (e.Button == MouseButtons.Right) canvasMenu.Show(canvas, e.Location);
        };

        // ---- 連線列 ----
        btnConnect.Click += (s, e) => ChooseConnection();
        btnReconnect.Click += (s, e) => Connect();

        // ---- 左上「工具箱」頁籤 ----
        toolbox.AddEntry("Input", "自建欄位（不對應資料表）");
        toolbox.AddEntry("SqlList", "SQL 清單（唯讀明細）");
        toolbox.AddEntry("Calc", "計算欄位（公式）");
        toolbox.AddEntry("Label", "文字標籤 (Label)");
        FormulaEditor.Fields = () => def.Fields;                // 屬性面板「公式」的編輯視窗列出畫面上的欄位
        // 也列出畫面上 Grid（單身、SQL 清單、單頭清單）的欄位：雙擊插入 SUM(欄位)，可以改成 COUNT、AVG、MAX、MIN
        FormulaEditor.DetailFields = () => def.Grids.SelectMany(g => g.Columns)
            .Where(c => !(c.IsCustom && c.CellType == GridCellKind.按鈕))
            .Select(c => (c.Column, c.Header ?? c.Column)).DistinctBy(c => c.Column, StringComparer.OrdinalIgnoreCase);
        toolbox.ItemActivated += kind => AddToolboxItem(kind, NextFreePoint());

        // 分隔線位置要等視窗有實際大小後才能設定
        Load += (s, e) =>
        {
            mainSplit.SplitterDistance = 360;
            rightSplit.SplitterDistance = Math.Max(200, rightSplit.Width - 300);
            leftSplit.SplitterDistance = (int)(leftSplit.Height * 0.6);
        };
        SetupPanelSplitters();

        // ---- 事件 ----
        txtTableFilter.TextChanged += (s, e) => FillTableList();
        // 篩選欄位放在「篩選資料表」下面（Dock = Top 依子控制項順序排，要排在 txtTableFilter 之前）
        tabTables.Controls.Add(txtColumnFilter);
        tabTables.Controls.SetChildIndex(txtColumnFilter, tabTables.Controls.GetChildIndex(txtTableFilter));
        txtTableFilter.PlaceholderText = "篩選資料表";
        columnFilterTimer.Tick += (s, e) => { columnFilterTimer.Stop(); FillTableList(); };
        txtColumnFilter.TextChanged += (s, e) => { columnFilterTimer.Stop(); columnFilterTimer.Start(); };
        txtColumnFilter.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape) { txtColumnFilter.Clear(); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { columnFilterTimer.Stop(); FillTableList(); e.SuppressKeyPress = true; }
        };
        FormClosed += (s, e) => columnFilterTimer.Dispose();
        treeTables.BeforeExpand += (s, e) => LoadColumnNodes(e.Node);
        treeTables.AfterSelect += (s, e) => OnTreeSelect(e.Node);
        // 欄位可以多選：Ctrl 點選加減、Shift 點選一段（同一個資料表裡），選好的一起拖到畫面或雙擊加入
        var columnPick = new TreeColumnPicker(treeTables);
        treeTables.ItemDrag += (s, e) =>
        {
            if (e.Item is TreeNode { Tag: ColumnDragData data })
            {
                var many = columnPick.DragSet((TreeNode)e.Item).Select(n => n.Tag).OfType<ColumnDragData>().ToArray();
                if (many.Length > 1) DoDragDrop(many, DragDropEffects.Copy);
                else DoDragDrop(data, DragDropEffects.Copy);
            }
            else if (e.Item is TreeNode { Tag: ValueTuple<string, string> t })
                DoDragDrop(new TableDragData { Schema = t.Item1, Table = t.Item2 }, DragDropEffects.Copy);
        };
        columnPick.DoubleClicked += nodes =>
        {
            var columns = nodes.Select(n => n.Tag).OfType<ColumnDragData>().ToList();
            if (columns.Count > 0) AddFields(columns, NextFreePoint());
        };
        canvas.DragEnter += (s, e) =>
            e.Effect = e.Data.GetDataPresent(typeof(ColumnDragData)) || e.Data.GetDataPresent(typeof(ColumnDragData[]))
                    || e.Data.GetDataPresent(typeof(TableDragData))
                    || e.Data.GetDataPresent(typeof(ToolboxDragData))
                ? DragDropEffects.Copy : DragDropEffects.None;
        canvas.DragDrop += (s, e) =>
        {
            Point p = canvas.PointToClient(new Point(e.X, e.Y));
            var location = new Point(Snap(p.X), Snap(p.Y));
            if (e.Data.GetData(typeof(ColumnDragData[])) is ColumnDragData[] columns)
                AddFields(columns, location);
            else if (e.Data.GetData(typeof(ColumnDragData)) is ColumnDragData column)
                AddField(column, location);
            else if (e.Data.GetData(typeof(TableDragData)) is TableDragData table)
                AddGrid(table, location);
            else if (e.Data.GetData(typeof(ToolboxDragData)) is ToolboxDragData tool)
                AddToolboxItem(tool.Kind, location);
        };
        // 畫面空白處：抓邊緣調整畫面大小（拖出外框會自動捲動延伸），其他地方拉框圈選欄位
        canvasResizer = new CanvasResizer(canvas, canvasHost, () => new Size(def.Width, def.Height), size =>
        {
            Size min = MinCanvasSize();
            def.Width = Math.Max(min.Width, size.Width);
            def.Height = Math.Max(min.Height, size.Height);
            ApplyCanvasSize();
        });
        canvas.MouseDown += (s, e) => OnCanvasMouseDown(e);
        canvas.MouseMove += (s, e) => OnCanvasMouseMove(e);
        canvas.MouseUp += (s, e) => OnCanvasMouseUp();
        canvas.Paint += (s, e) =>                          // 右下角畫出可拖曳的格紋
            ControlPaint.DrawSizeGrip(e.Graphics, canvas.BackColor, canvas.ClientSize.Width - 16, canvas.ClientSize.Height - 16, 16, 16);
        propertyGrid.PropertyValueChanged += (s, e) =>
        {
            // 變數名稱不能跟畫面上其他欄位（或單頭資料表的欄位）同名
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(FieldDefinition.VariableName)
                && selection.FirstOrDefault()?.Model is FieldDefinition renamed
                && (def.Fields.Any(f => f != renamed && f.Column.Equals(renamed.Column, StringComparison.OrdinalIgnoreCase))
                    || MasterTableColumns().Any(c => c.Name.Equals(renamed.Column, StringComparison.OrdinalIgnoreCase))))
            {
                MessageBox.Show($"「{renamed.Column}」已經有其他欄位在用了，請換一個變數名稱。", "提醒");
                renamed.Column = e.OldValue as string ?? renamed.Column;
                propertyGrid.Refresh();
            }
            // 清單 SQL 改了：SQL 多出來的欄位加到清單欄位（只顯示），拿掉的跟著移除
            if (e.ChangedItem?.PropertyDescriptor?.Name == nameof(GridDefinition.ListSql) && selection.FirstOrDefault()?.Model is GridDefinition listGrid)
                SyncListSqlColumns(listGrid);
            foreach (var box in selection) box.RefreshFromModel();     // 多選時屬性面板會一次改全部
            ApplyCanvasSize();
            UpdateStatus(e.ChangedItem?.PropertyDescriptor?.Name == nameof(FieldDefinition.Formula) ? "公式已更新" : null);
        };

        SetConnection(null, DbKind.SqlServer);
        NewForm();

        // Ctrl+Z 復原、Ctrl+Y 取消復原：記錄整個畫面定義的快照
        history = new UndoHistory(this, () => def.ToJson(), RestoreSnapshot);
    }

    private UndoHistory history;

    /// <summary>
    /// Delete：刪除選取的欄位；Ctrl+A：全選畫面上的欄位；Ctrl+Z：復原；Ctrl+Y（或 Ctrl+Shift+Z）：取消復原。
    /// 正在篩選框或屬性面板打字時不攔截，讓按鍵照常作用在文字上
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool typing = txtTableFilter.Focused || txtColumnFilter.Focused || propertyGrid.ContainsFocus || columnGrid.ContainsFocus;
        if (!UndoHistory.IsEditingText() && keyData == (Keys.Control | Keys.Z))
        {
            UpdateStatus(history.Undo() ? "已復原上一個動作（Ctrl+Y 取消復原）" : "沒有可以復原的動作");
            return true;
        }
        if (!UndoHistory.IsEditingText() && (keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z)))
        {
            UpdateStatus(history.Redo() ? "已取消復原（重做）" : "沒有可以重做的動作");
            return true;
        }
        if (!typing && keyData == Keys.Delete && selection.Count > 0)
        {
            RemoveSelectedField();
            return true;
        }
        if (!typing && keyData == (Keys.Control | Keys.A))
        {
            SetSelection(canvas.Controls.OfType<DesignBox>());
            return true;
        }
        if (!typing && !UndoHistory.IsEditingText() && keyData == (Keys.Control | Keys.C) && selection.Count > 0)
        {
            CopySelection();
            return true;
        }
        if (!typing && !UndoHistory.IsEditingText() && keyData == (Keys.Control | Keys.V) && !DesignClipboard.IsEmpty)
        {
            PasteClipboard();
            return true;
        }
        if (!typing && !UndoHistory.IsEditingText() && keyData == (Keys.Control | Keys.V) && DesignClipboard.EmptyReason != null)
        {
            MessageBox.Show(this, "沒有東西可以貼上。\r\n\r\n" + DesignClipboard.EmptyReason, "貼上", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================= 左右面板寬度 =================

    /// <summary>
    /// 左邊（資料表 / 工具箱 / 欄位屬性）、右邊（屬性）面板和畫面之間的分隔線看得到、可以拖曳調整寬度；
    /// 工具列「左側面板」「屬性面板」可以整個隱藏，讓設計畫面看到全貌
    /// </summary>
    private void SetupPanelSplitters()
    {
        foreach (var split in new[] { mainSplit, rightSplit, leftSplit })
        {
            split.SplitterWidth = 6;
            split.BackColor = SystemColors.ControlDark;           // SplitContainer 的底色就是分隔線的顏色
            split.Panel1.BackColor = split.Panel2.BackColor = SystemColors.Control;
            split.Panel1MinSize = split.Panel2MinSize = 80;
        }
        mainSplit.Panel1MinSize = 150;                            // 左側面板太窄時資料表清單看不到字
        rightSplit.Panel2MinSize = 150;

        var btnLeftPanel = new ToolStripButton("左側面板")
        {
            CheckOnClick = true, Checked = true, Alignment = ToolStripItemAlignment.Right,
            ToolTipText = "顯示 / 隱藏左邊的資料表、工具箱、欄位屬性（分隔線也可以直接拖曳調整寬度）",
        };
        var btnPropertyPanel = new ToolStripButton("屬性面板")
        {
            CheckOnClick = true, Checked = true, Alignment = ToolStripItemAlignment.Right,
            ToolTipText = "顯示 / 隱藏右邊的屬性面板（分隔線也可以直接拖曳調整寬度）",
        };
        btnLeftPanel.CheckedChanged += (s, e) => mainSplit.Panel1Collapsed = !btnLeftPanel.Checked;
        btnPropertyPanel.CheckedChanged += (s, e) => rightSplit.Panel2Collapsed = !btnPropertyPanel.Checked;
        // 靠右的項目照加入順序由右往左排
        toolStrip.Items.Add(btnPropertyPanel);
        toolStrip.Items.Add(btnLeftPanel);
    }

    // ================= 單頭清單的清單 SQL =================

    /// <summary>屬性面板「清單 SQL」的「…」用：這個畫面設計提供自動組的 SQL、執行 SQL 取欄位（有好幾個畫面設計開著時用目前作用中的）</summary>
    private void HookListSqlEditor()
    {
        ListSqlEditor.Generate = GeneratedListSql;
        ListSqlEditor.ReadColumns = sql => string.IsNullOrWhiteSpace(connectionString)
            ? throw new InvalidOperationException("還沒有連線資料庫。") : SqlList.ReadColumns(connectionString, sql);
    }

    /// <summary>
    /// 單頭清單目前自動組的 SELECT（跟執行時一樣的欄位、JOIN），和畫面要用到的欄位名稱（清單 SQL 要 SELECT 出來）
    /// </summary>
    private (string Sql, IReadOnlyCollection<string> Required) GeneratedListSql(GridDefinition g)
    {
        var d = def.Dialect;
        var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new HashSet<string>();
        void Add(string name, string alias, string source)
        {
            if (string.IsNullOrEmpty(alias)) columns.TryAdd(name, GridSql.Base(d, name));
            else if (def.Joins.Any(j => j.Alias == alias) && columns.TryAdd(name, $"{GridSql.Joined(d, alias, source)} AS {d.Quote(name)}")) aliases.Add(alias);
        }
        foreach (var f in def.Fields.Where(f => !f.IsCalculated)) Add(f.Column, f.JoinAlias, f.SourceColumn);
        foreach (var master in def.Grids.Where(x => !x.IsMasterList && !x.IsSqlList).SelectMany(x => x.Links).Select(l => l.Master)) Add(master, null, null);
        foreach (var c in g.Columns.Where(c => !c.ScreenOnly && !c.FromListSql)) Add(c.Column, c.JoinAlias, c.SourceColumn);
        string from = GridSql.From(d, def.FullTableName, def.Joins, aliases).Replace(" LEFT JOIN ", "\r\n  LEFT JOIN ");
        return ("SELECT " + string.Join(",\r\n       ", columns.Values) + "\r\nFROM " + from, columns.Keys.ToList());
    }

    /// <summary>清單 SQL 多出來的欄位加到清單欄位最後面（只顯示，預設顯示）；SQL 拿掉的、改回自動組時移除</summary>
    private void SyncListSqlColumns(GridDefinition g)
    {
        List<GridColumnDefinition> sqlColumns = new();
        if (!string.IsNullOrWhiteSpace(g.ListSql) && !string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                sqlColumns = SqlList.ReadColumns(connectionString, g.ListSql);
            }
            catch (Exception ex)
            {
                MessageBox.Show("清單 SQL 執行失敗（清單欄位沒有更新）：" + ex.Message, "清單 SQL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        var names = sqlColumns.Select(c => c.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        g.Columns.RemoveAll(c => c.FromListSql && !names.Contains(c.Column));
        foreach (var c in sqlColumns.Where(c => !g.Columns.Any(x => x.Column.Equals(c.Column, StringComparison.OrdinalIgnoreCase))))
        {
            c.Visible = true;
            c.NoEntry = true;
            c.FromListSql = true;
            g.Columns.Add(c);
        }
    }

    // ================= 複製 / 貼上 =================

    /// <summary>
    /// Ctrl+C：複製選取的按鈕、文字標籤、計算欄位、SQL 清單；
    /// 資料表的欄位、資料表的 Grid 一個欄位只能放一次，不複製
    /// </summary>
    private void CopySelection()
    {
        var fields = selection.OfType<FieldBox>().Select(b => b.Field).Where(f => f.IsCalculated).ToList();     // 文字標籤也是 IsCalculated
        var buttons = selection.OfType<ButtonBox>().Select(b => b.ButtonDef).ToList();
        var grids = selection.OfType<GridBox>().Select(b => b.GridDef).Where(g => g.IsSqlList).ToList();
        int copied = fields.Count + buttons.Count + grids.Count;
        if (copied == 0)
        {
            const string reason = "選取的是資料表的欄位或 Grid：同一個欄位只能放一次，不能複製（按鈕、文字標籤、計算欄位、SQL 清單可以複製）";
            DesignClipboard.Clear(reason);              // 不要讓 Ctrl+V 貼出上一次複製的東西
            UpdateStatus(reason);
            return;
        }
        DesignClipboard.Copy(fields, buttons, grids, Enumerable.Empty<EditListDefinition>());
        UpdateStatus($"已複製 {copied} 個元件，按 Ctrl+V 貼上" + (copied < selection.Count ? $"（{selection.Count - copied} 個資料表欄位 / Grid 不能複製，略過）" : ""));
    }

    /// <summary>Ctrl+V：貼上複製的元件（新的一份，位置往右下錯開）；文字標籤、計算欄位取新的名稱</summary>
    private void PasteClipboard()
    {
        var (fields, buttons, grids, _, _) = DesignClipboard.Paste();
        if (fields.Count + buttons.Count + grids.Count == 0)
        {
            UpdateStatus("複製的元件不能貼在這裡（編輯視窗的 SQL 清單只能貼在編輯視窗版面）");
            return;
        }
        var used = new HashSet<string>(UsedFieldNames(), StringComparer.OrdinalIgnoreCase);
        var boxes = new List<DesignBox>();
        foreach (var f in fields)
        {
            f.Column = DesignClipboard.UniqueName(f.IsTextLabel ? "標籤" : "計算", used);
            def.Fields.Add(f);
            boxes.Add(AddBox(f));
        }
        foreach (var b in buttons)
        {
            def.Buttons.Add(b);
            boxes.Add(AttachBox(new ButtonBox(b)));
        }
        foreach (var g in grids)
        {
            def.Grids.Add(g);
            boxes.Add(AddGridBox(g));
        }
        SetSelection(boxes);
        ApplyCanvasSize();
        UpdateStatus($"已貼上 {boxes.Count} 個元件（已選取，可以直接拖曳到要放的位置）");
    }

    private static int Snap(int v) => Math.Max(0, (int)Math.Round(v / (double)DesignBox.Grid) * DesignBox.Grid);

    // ================= 連線與資料表清單 =================

    /// <summary>開啟連線設定視窗，輸入伺服器、資料庫、帳號、密碼後連線</summary>
    private void ChooseConnection()
    {
        using var dlg = new ConnectionDialog(connectionString, databaseType);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SetConnection(dlg.ConnectionString, dlg.DatabaseType);
        Connect();
    }

    private void SetConnection(string value, DbKind kind)
    {
        connectionString = value;
        databaseType = kind;
        DbDialect.Register(value, kind);
        lblConn.Text = ConnectionDialog.Describe(value);  // 畫面上不顯示資料庫路徑（伺服器、資料庫、帳號）
    }

    /// <summary>
    /// 開檔後自動連線：檔案裡有存連線就直接連，不用再按「重新連線」。
    /// 連不上不跳視窗，只在狀態列提示（之後可以再按「重新連線」或「設定連線…」）
    /// </summary>
    private void AutoConnect(string openedMessage)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        try
        {
            Cursor = Cursors.WaitCursor;
            UpdateStatus(openedMessage + "，連線中…");
            Application.DoEvents();
            allTables = SchemaReader.GetTables(connectionString);
            columnCache.Clear();
            allColumnNames = null;
            columnGrid.SelectedObject = null;
            FillTableList();
            ReloadDefTableColumns();
            UpdateStatus($"{openedMessage}，已連線，共 {allTables.Count} 個資料表");
        }
        catch (Exception ex)
        {
            UpdateStatus($"{openedMessage}，自動連線失敗（{ex.Message}），可按「重新連線」或「設定連線…」");
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void Connect()
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            ChooseConnection();
            return;
        }
        try
        {
            Cursor = Cursors.WaitCursor;
            allTables = SchemaReader.GetTables(connectionString);
            columnCache.Clear();                               // 可能換了資料庫，欄位要重讀
            allColumnNames = null;
            columnGrid.SelectedObject = null;
            def.DatabaseType = databaseType;
            def.ConnectionString = connectionString;
            FillTableList();
            ReloadDefTableColumns();
            UpdateStatus($"已連線，共 {allTables.Count} 個資料表");
        }
        catch (Exception ex)
        {
            MessageBox.Show("連線失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /// <summary>
    /// 樹狀清單：第一層是資料表，展開後才去資料庫讀欄位（資料表很多，一次全讀太慢）
    /// </summary>
    private void FillTableList()
    {
        string keyword = txtTableFilter.Text.Trim();
        string columnKeyword = txtColumnFilter.Text.Trim();
        var tables = allTables.Where(t => keyword == "" || t.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        if (columnKeyword != "")
        {
            var names = LoadAllColumnNames();
            if (names != null)
                tables = tables.Where(t => names.TryGetValue($"{t.Schema}.{t.Name}", out var cols) &&
                                           cols.Any(c => c.Contains(columnKeyword, StringComparison.OrdinalIgnoreCase)));
        }
        var list = tables.ToList();

        treeTables.BeginUpdate();
        treeTables.Nodes.Clear();
        foreach (var t in list)
        {
            var tableNode = new TreeNode($"{t.Schema}.{t.Name}") { Tag = t };
            tableNode.Nodes.Add(LoadingNodeText);      // 先放一個假節點，才會出現可展開的「+」
            treeTables.Nodes.Add(tableNode);
        }
        // 篩選欄位時直接展開，看得到符合的欄位（資料表太多就不自動展開，自己點開）
        if (columnKeyword != "" && list.Count <= AutoExpandLimit)
            foreach (TreeNode node in treeTables.Nodes) node.Expand();
        treeTables.EndUpdate();
        if (treeTables.Nodes.Count > 0) treeTables.Nodes[0].EnsureVisible();
        if (columnKeyword != "")
            UpdateStatus(list.Count > AutoExpandLimit
                ? $"有欄位符合「{columnKeyword}」的資料表共 {list.Count} 個（超過 {AutoExpandLimit} 個不自動展開，可再篩選資料表）"
                : $"有欄位符合「{columnKeyword}」的資料表共 {list.Count} 個");
    }

    /// <summary>所有資料表的欄位名稱（第一次用才讀，之後用快取）；讀不到回傳 null（就不篩欄位）</summary>
    private Dictionary<string, List<string>> LoadAllColumnNames()
    {
        if (allColumnNames != null) return allColumnNames;
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            Cursor = Cursors.WaitCursor;
            return allColumnNames = SchemaReader.GetAllColumnNames(connectionString);
        }
        catch (Exception ex)
        {
            UpdateStatus("讀取欄位清單失敗：" + ex.Message);
            return null;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /// <summary>欄位符合「篩選欄位」（名稱或說明）；沒有輸入就全部符合</summary>
    private bool MatchesColumnFilter(ColumnInfo c)
    {
        string kw = txtColumnFilter.Text.Trim();
        return kw == "" || c.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(c.Description) && c.Description.Contains(kw, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>展開資料表時，把假節點換成實際的欄位節點</summary>
    private void LoadColumnNodes(TreeNode tableNode)
    {
        if (tableNode.Tag is not ValueTuple<string, string> t) return;
        if (tableNode.Nodes.Count != 1 || tableNode.Nodes[0].Text != LoadingNodeText) return;
        var columns = GetColumnsCached(t.Item1, t.Item2);
        tableNode.Nodes.Clear();
        if (columns == null) return;
        foreach (var c in columns.Where(MatchesColumnFilter))
        {
            string type = c.MaxLength > 0 ? $"{c.DataType}({c.MaxLength})" : c.MaxLength == -1 ? $"{c.DataType}(max)" : c.DataType;
            string text = $"{c.Name}  {type}"
                        + (c.IsPrimaryKey ? "  [鍵]" : "")
                        + (c.IsRequiredOnInsert ? "  [必填]" : "")
                        + (string.IsNullOrWhiteSpace(c.Description) ? "" : $"  {c.Description}");
            tableNode.Nodes.Add(new TreeNode(text)
            {
                Tag = new ColumnDragData { Schema = t.Item1, Table = t.Item2, Column = c },
                ForeColor = c.IsPrimaryKey ? Color.DarkBlue : treeTables.ForeColor,
            });
        }
    }

    /// <summary>點選資料表：記住它（給「加入全部欄位」用）；點選欄位：下方顯示該欄位屬性</summary>
    private void OnTreeSelect(TreeNode node)
    {
        switch (node.Tag)
        {
            case ValueTuple<string, string> t:
                SetBrowsingTable(t.Item1, t.Item2);
                columnGrid.SelectedObject = null;
                break;
            case ColumnDragData data:
                SetBrowsingTable(data.Schema, data.Table);
                columnGrid.SelectedObject = data.Column;
                break;
        }
    }

    private void SetBrowsingTable(string schema, string table)
    {
        browsingSchema = schema;
        browsingTable = table;
        browsingColumns = GetColumnsCached(schema, table) ?? new List<ColumnInfo>();
    }

    /// <summary>讀取資料表欄位（讀過的直接用快取）；失敗時顯示訊息並回傳 null</summary>
    private List<ColumnInfo> GetColumnsCached(string schema, string table)
    {
        string key = $"{schema}.{table}";
        if (columnCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            Cursor = Cursors.WaitCursor;
            var columns = SchemaReader.GetColumns(connectionString, schema, table);
            columnCache[key] = columns;
            return columns;
        }
        catch (Exception ex)
        {
            MessageBox.Show("讀取欄位失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /// <summary>畫面已綁定資料表時，重讀該資料表全部欄位，用來檢查漏放的必填欄位</summary>
    private void ReloadDefTableColumns()
    {
        defTableColumns = new List<ColumnInfo>();
        if (def.TableName == null || string.IsNullOrWhiteSpace(def.ConnectionString)) return;
        try
        {
            defTableColumns = SchemaReader.GetColumns(def.ConnectionString, def.TableSchema, def.TableName);
        }
        catch
        {
            // 連不上時只是少了提醒，不影響設計
        }
    }

    // ================= 欄位放置 =================

    /// <summary>一次放好幾個欄位：從 location 開始由上往下排（照資料表欄位的順序）</summary>
    private void AddFields(IEnumerable<ColumnDragData> columns, Point location)
    {
        int y = location.Y;
        var added = new HashSet<FieldDefinition>();
        foreach (var data in columns)
        {
            int before = def.Fields.Count;
            AddField(data, new Point(location.X, y));
            if (def.Fields.Count == before) continue;               // 已經在畫面上了（沒有新增）
            added.Add(def.Fields[^1]);
            y += Math.Max(32, def.Fields[^1].Height + 6);
        }
        // 一起放的標籤寬度一樣（用最長的那個），輸入框才對齊
        FieldBox.FitLabelWidths(canvas.Controls.OfType<FieldBox>().Where(b => added.Contains(b.Field)).ToList());
    }

    /// <summary>新放上畫面的欄位：高度用新欄位預設、標籤寬度貼齊文字（左邊不留空白）</summary>
    private FieldBox AddNewFieldBox(FieldDefinition field)
    {
        field.Height = FieldDefinition.NewFieldHeight;
        var box = AddBox(field);
        box.FitLabelWidth();
        return box;
    }

    private void AddField(ColumnDragData data, Point location)
    {
        if (data?.Column == null) return;
        if (def.TableName == null)
            SetMasterTable(data.Schema, data.Table);      // 第一個放上來的欄位決定這個畫面的單頭資料表
        else if (def.TableSchema != data.Schema || def.TableName != data.Table)
        {
            // 其他資料表的欄位：用 JOIN 帶到單頭（只顯示）；要放其他資料表當單身，是把整個資料表拖到畫面上
            AddJoinField(data, location);
            return;
        }

        var existing = def.Fields.FirstOrDefault(f => f.Column == data.Column.Name);
        if (existing != null)
        {
            AddQueryCopy(existing, location);
            return;
        }

        var c = data.Column;
        var field = new FieldDefinition
        {
            Column = c.Name,
            DataType = c.DataType,
            MaxLength = c.MaxLength,
            IsNullable = c.IsNullable,
            IsIdentity = c.IsIdentity,
            IsKey = c.IsPrimaryKey,
            NoEntry = c.IsIdentity,                                  // 自動編號由資料庫產生，預設只顯示
            Label = string.IsNullOrWhiteSpace(c.Description) ? c.Name : c.Description,
            X = location.X,
            Y = location.Y,
            Width = TypeHelper.SuggestWidth(c),
        };
        def.Fields.Add(field);
        SelectBox(AddNewFieldBox(field));
        ApplyCanvasSize();
        UpdateStatus();
    }

    /// <summary>
    /// 已經在畫面上的欄位再放一個：複本只當查詢條件（查詢時可以輸入，新增、修改不能輸入、不存檔），
    /// 例如條件畫面放好幾個「產品編號」輸入不同關鍵字
    /// </summary>
    private void AddQueryCopy(FieldDefinition existing, Point location)
    {
        var copy = existing.Clone();
        copy.QueryOnly = true;
        copy.IsKey = false;                                        // 主鍵、公式、編號、預設值都只屬於原本那個欄位
        copy.Formula = null;
        copy.NumberRule = null;
        copy.DefaultValue = null;
        copy.X = location.X;
        copy.Y = location.Y;
        def.Fields.Add(copy);
        SelectBox(AddBox(copy));
        ApplyCanvasSize();
        UpdateStatus($"已再放一個「{existing.Label}」（{existing.Column}）：只當查詢條件，新增、修改時不能輸入、不存檔");
    }

    /// <summary>決定這個畫面的單頭資料表（第一個放上來的欄位，或空白畫面上第一個拖進來的整個資料表）</summary>
    private void SetMasterTable(string schema, string table)
    {
        def.TableSchema = schema;
        def.TableName = table;
        def.DatabaseType = databaseType;
        def.ConnectionString = connectionString;
        if (def.Title == "新畫面") def.Title = table;
        defTableColumns = (GetColumnsCached(schema, table) ?? new List<ColumnInfo>()).ToList();
    }

    // ================= 單頭 JOIN =================

    /// <summary>
    /// 把其他資料表的欄位放到單頭：用 LEFT JOIN 帶出來，只顯示、不寫回資料庫（例如用廠商編號帶出廠商名稱）。
    /// 同一個資料表已經 JOIN 過就沿用原本的關聯條件；還沒有就先設定關聯條件（單頭欄位 = 關聯資料表欄位）
    /// </summary>
    private void AddJoinField(ColumnDragData data, Point location)
    {
        var join = def.Joins.FirstOrDefault(j => string.Equals(j.TableSchema, data.Schema, StringComparison.OrdinalIgnoreCase)
                                              && string.Equals(j.TableName, data.Table, StringComparison.OrdinalIgnoreCase));
        if (join != null)
        {
            var existing = def.Fields.FirstOrDefault(f => f.JoinAlias == join.Alias && string.Equals(f.SourceColumn, data.Column.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                AddQueryCopy(existing, location);
                return;
            }
            var c = data.Column;
            AddJoinFieldBox(join, UniqueFieldName(join.TableName, c.Name), string.IsNullOrWhiteSpace(c.Description) ? c.Name : c.Description, c, location);
            UpdateStatus($"已加入 {join.TableName}.{c.Name}（沿用 JOIN {join.Alias} 的關聯條件：{join.LinkText}）");
            return;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            MessageBox.Show("請先連線資料庫，再把其他資料表的欄位 JOIN 到單頭。", "提醒");
            return;
        }
        int n = 1;
        while (def.Joins.Any(j => j.Alias == $"J{n}")) n++;
        using var dlg = new JoinDialog(connectionString, $"J{n}", JoinLinkColumns(null), UsedFieldNames());
        dlg.ForMaster(data.Schema, data.Table, data.Column.Name);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        dlg.Join.LinkText = ToJoinLinkText(dlg.Join);
        def.Joins.Add(dlg.Join);
        AddJoinFieldBoxes(dlg.Join, dlg.NewColumns, location);
        UpdateStatus($"已 JOIN {dlg.Join.TableName}（{dlg.Join.LinkText}），帶進來的欄位只顯示、不會存檔。要改關聯條件：選欄位後按「編輯 → 單頭 JOIN 關聯條件」");
    }

    /// <summary>「編輯 → 單頭 JOIN 關聯條件」：修改選取的 JOIN 欄位所屬 JOIN 的關聯條件，也可以再勾選要放到單頭的欄位</summary>
    private void EditMasterJoin()
    {
        var field = selection.OfType<FieldBox>().Select(b => b.Field).FirstOrDefault(f => f.IsJoin);
        var join = field == null ? null : def.Joins.FirstOrDefault(j => j.Alias == field.JoinAlias);
        if (join == null)
        {
            MessageBox.Show("請先點選畫面上 JOIN 帶進來的欄位（標示 [JOIN] 的欄位），再修改它的關聯條件。", "提醒");
            return;
        }
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            MessageBox.Show("請先連線資料庫。", "提醒");
            return;
        }
        using var dlg = new JoinDialog(connectionString, join.Alias, JoinLinkColumns(join.Alias), UsedFieldNames());
        dlg.ForMaster(join.TableSchema, join.TableName, null, FromJoinLinkText(join.LinkText), def.Fields.Where(f => f.JoinAlias == join.Alias).Select(f => f.SourceColumn));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        join.LinkText = ToJoinLinkText(dlg.Join);
        AddJoinFieldBoxes(join, dlg.NewColumns, NextFreePoint());
        UpdateStatus($"JOIN {join.Alias}（{join.TableName}）的關聯條件：{join.LinkText}");
    }

    /// <summary>JOIN 設定視窗勾選的欄位放到單頭：第一個放在 location，其餘往下排</summary>
    private void AddJoinFieldBoxes(GridJoinDefinition join, List<GridColumnDefinition> columns, Point location)
    {
        var remote = GetColumnsCached(join.TableSchema, join.TableName) ?? new List<ColumnInfo>();
        foreach (var (c, i) in columns.Select((c, i) => (c, i)))
        {
            var info = remote.FirstOrDefault(r => r.Name == c.SourceColumn) ?? new ColumnInfo { Name = c.SourceColumn, DataType = c.DataType, MaxLength = c.MaxLength };
            AddJoinFieldBox(join, c.Column, c.Header, info, new Point(location.X, location.Y + i * 30));
        }
    }

    /// <summary>放一個 JOIN 帶進來的欄位到單頭（只顯示），畫面有單頭清單時也加到清單上</summary>
    private void AddJoinFieldBox(GridJoinDefinition join, string name, string label, ColumnInfo c, Point location)
    {
        var field = new FieldDefinition
        {
            Column = name,
            DataType = c.DataType,
            MaxLength = c.MaxLength,
            IsNullable = true,                                       // LEFT JOIN 對不到時是空白
            NoEntry = true,                                          // 關聯資料表的欄位只顯示，不寫回資料庫
            JoinAlias = join.Alias,
            SourceColumn = c.Name,
            Label = label,
            X = location.X,
            Y = location.Y,
            Width = TypeHelper.SuggestWidth(c),
        };
        def.Fields.Add(field);
        var list = def.Grids.FirstOrDefault(g => g.IsMasterList && !g.IsSqlList);
        if (list != null && list.Columns.All(x => !x.Column.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            var column = ToListColumn(field);
            if (list.HasEditLayout) column.EditVisible = false;         // 編輯視窗版面設計過了，不要疊在左上角
            list.Columns.Add(column);
            canvas.Controls.OfType<GridBox>().FirstOrDefault(b => b.GridDef == list)?.RefreshFromModel();
        }
        SelectBox(AddNewFieldBox(field));
        ApplyCanvasSize();
    }

    /// <summary>單頭 JOIN 欄位放到單頭清單上的欄位（同樣只顯示）</summary>
    private static GridColumnDefinition ToListColumn(FieldDefinition f) => new()
    {
        Column = f.Column,
        DataType = f.DataType,
        MaxLength = f.MaxLength,
        IsNullable = true,
        Header = f.Label,
        Width = Math.Clamp(f.Width, 60, 200),
        NoEntry = true,
        JoinAlias = f.JoinAlias,
        SourceColumn = f.SourceColumn,
    };

    /// <summary>
    /// 單頭 JOIN 關聯條件左邊的選項：單頭資料表的欄位，加上別的 JOIN 帶進來的單頭欄位（例如用 J1 帶出的客戶名稱再 JOIN 客戶資料）；
    /// 正在修改的 JOIN 自己帶進來的欄位不列（不能自己接自己）
    /// </summary>
    private List<ColumnInfo> JoinLinkColumns(string editingAlias) =>
        MasterTableColumns()
            .Concat(def.Fields.Where(f => f.IsJoin && !f.IsCalculated && f.JoinAlias != editingAlias)
                              .Select(f => new ColumnInfo { Name = f.Column, DataType = f.DataType, MaxLength = f.MaxLength }))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    /// <summary>關聯條件左邊是 JOIN 帶進來的欄位時，存成「別名.原始欄位」（查詢時接在那個 JOIN 後面）</summary>
    private string ToJoinLinkText(GridJoinDefinition join) =>
        string.Join(", ", join.Links.Select(l =>
            def.Fields.FirstOrDefault(f => f.IsJoin && f.Column.Equals(l.Master, StringComparison.OrdinalIgnoreCase)) is { } jf
                ? $"{jf.JoinAlias}.{jf.SourceColumn}={l.Detail}" : $"{l.Master}={l.Detail}"));

    /// <summary>修改既有 JOIN 時，「別名.原始欄位」換回單頭欄位名稱，關聯條件的下拉選單才對得上</summary>
    private string FromJoinLinkText(string linkText) =>
        string.Join(", ", GridDefinition.ParseLinks(linkText).Select(l =>
            l.Master.IndexOf('.') is > 0 and var dot
            && def.Fields.FirstOrDefault(f => f.IsJoin && f.JoinAlias == l.Master[..dot]
                                              && string.Equals(f.SourceColumn, l.Master[(dot + 1)..], StringComparison.OrdinalIgnoreCase)) is { } jf
                ? $"{jf.Column}={l.Detail}" : $"{l.Master}={l.Detail}"));

    /// <summary>單頭資料表的全部欄位（JOIN 關聯條件左邊的選項）</summary>
    private List<ColumnInfo> MasterTableColumns() =>
        defTableColumns.Count > 0 ? defTableColumns
        : string.IsNullOrWhiteSpace(def.TableName) || string.IsNullOrWhiteSpace(connectionString) ? new List<ColumnInfo>()   // 還沒有單頭或沒連線（例如只放自建欄位）：不讀資料庫
        : GetColumnsCached(def.TableSchema, def.TableName) ?? new List<ColumnInfo>();

    /// <summary>單頭已經用掉的欄位名稱（畫面欄位、單頭資料表欄位、單頭清單欄位），JOIN 帶進來的欄位不能重複</summary>
    private List<string> UsedFieldNames() =>
        def.Fields.Select(f => f.Column).Concat(MasterTableColumns().Select(c => c.Name))
            .Concat(def.Grids.Where(g => g.IsMasterList && !g.IsSqlList).SelectMany(g => g.Columns).Select(c => c.Column))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>JOIN 欄位顯示用的名稱：重複時加上資料表名稱，還是重複就加編號（同 JoinDialog）</summary>
    private string UniqueFieldName(string table, string source)
    {
        var used = new HashSet<string>(UsedFieldNames(), StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(source)) return source;
        string name = $"{table}_{source}";
        for (int n = 2; used.Contains(name); n++) name = $"{table}_{source}{n}";
        return name;
    }

    private void AddAllColumns()
    {
        if (browsingTable == null)
        {
            MessageBox.Show("請先在左邊選一個資料表。", "提醒");
            return;
        }
        foreach (var c in browsingColumns.Where(c => def.Fields.All(f => f.Column != c.Name)))
            AddField(new ColumnDragData { Schema = browsingSchema, Table = browsingTable, Column = c }, NextFreePoint());
    }

    /// <summary>雙擊或「加入全部欄位」時，自動排在最後一個欄位下方</summary>
    private Point NextFreePoint()
    {
        if (def.Fields.Count == 0) return new Point(20, 20);
        var last = def.Fields.OrderBy(f => f.Y).Last();
        return new Point(20, last.Y + 30);
    }
    /// <summary>
    /// 在設計模式加上Field Box
    /// FieldBox 是設計畫面上的一個欄位，也就是你在畫面設計或編輯視窗版面上看到、可以拖來拖去的「標籤 + 輸入框」那一組（FieldBox.cs）。
    ///
    ///     組成
    /// 
    ///     左邊是一個 Label，顯示欄位標籤，例如「客戶編號」。
    /// 右邊是一個 RoundedInputPreview，畫成跟執行時一樣的圓角輸入框，裡面是灰字提示，例如「單號［唯讀］」。
    /// Field 屬性指向它對應的 FieldDefinition，也就是存在 JSON 裡的那個欄位設定。
    /// 
    /// 在設計畫面上能做的事
    /// 
    /// 拖曳可以移動位置，Field.X、Field.Y 會跟著改。
    /// 拖右邊緣可以調整輸入框寬度。
    /// 拖左邊緣可以調整標籤寬度，輸入框的位置不動。
    /// 點選之後，右邊屬性面板顯示的就是它的 FieldDefinition。
    /// 
    /// 它只在設計時用
    /// 執行時（RuntimeForm、ERPClient）不會用到 FieldBox，而是依照 FieldDefinition 建出真正的 TextBox、ComboBox 等控制項。所以 FieldBox 是「長得像」的預覽，本身不能輸入資料。
    /// 
    /// 同一家族的其他元件
    /// 它們都繼承 DesignBox（一個 Panel）。選取、拖曳移動、拖邊緣調整大小這些共用的行為寫在 DesignBox，實際移動則由設計視窗處理，這樣才能多選一起移。
    /// 
    /// 類別 設計畫面上的什麼
    /// FieldBox 欄位（標籤 + 輸入框），文字標籤也是用它
    /// ButtonBox   按鈕
    /// GridBox 單身 Grid
    /// EditListBox 編輯視窗上的明細清單
    /// PrintItemBox 列印樣板上的文字、欄位、圖片、線條、方框
    /// </summary>
    /// <param name="field"></param>
    /// <returns></returns>
    private FieldBox AddBox(FieldDefinition field) => (FieldBox)AttachBox(new FieldBox(field));

    private GridBox AddGridBox(GridDefinition grid)
    {
        var box = (GridBox)AttachBox(new GridBox(grid));
        // 點一下就開欄位設定；按住 Ctrl 點是多選，不開
        box.Clicked += (s, e) =>
        {
            if (!ModifierKeys.HasFlag(Keys.Control)) EditGridColumns(box);
        };
        return box;
    }

    private DesignBox AttachBox(DesignBox box)
    {
        box.Pressed += (s, e) => OnBoxPressed((DesignBox)s);
        box.Dragging += (s, delta) => MoveSelection((DesignBox)s, delta);
        box.DragFinished += (s, e) => { dragStarts = null; propertyGrid.Refresh(); ApplyCanvasSize(); };
        box.Resized += (s, e) => { propertyGrid.Refresh(); ApplyCanvasSize(); };
        box.ResizeCompanions = () => box.IsSelected ? selection.ToList() : Enumerable.Empty<DesignBox>();   // 多選時拖邊緣一起調整
        canvas.Controls.Add(box);
        if (box is FieldBox) box.RefreshFromModel();       // 加進畫面後才知道底色，標籤文字顏色要重算
        if (box is ButtonBox bb) bb.DoubleClick += (s, e) => OpenPrintDesigner(bb);
        return box;
    }

    /// <summary>雙擊「列印報表」按鈕：開啟列印樣板設計（資料表、主鍵用這個畫面的）</summary>
    private void OpenPrintDesigner(ButtonBox box)
    {
        if (box.ButtonDef.Action != ButtonAction.列印報表) return;
        DesignPrintTemplate(box.ButtonDef);
    }

    /// <summary>屬性面板「列印樣板檔」的「…」也走這裡</summary>
    public bool DesignPrintTemplate(ButtonDefinition b)
    {
        string folder = currentFilePath != null ? Path.GetDirectoryName(currentFilePath) : FormDefinition.DefaultFolder;
        bool changed = PrintDesignerForm.OpenFor(b, this, folder, connectionString, def.TableSchema, def.TableName,
                                                 def.MasterKeys.Select(k => k.Column));
        if (changed) propertyGrid.Refresh();
        return changed;
    }

    // ================= 工具箱 =================

    private void AddToolboxItem(string kind, Point location)
    {
        if (kind == "Button") AddButton(location);
        else if (kind == "ComboBox") AddKindField(location, InputKind.下拉選單);
        else if (kind == "DatePicker") AddKindField(location, InputKind.日期選擇);
        else if (kind == "CheckBox") AddKindField(location, InputKind.勾選框);
        else if (kind == "RadioButton") AddKindField(location, InputKind.選項按鈕);
        else if (kind == "SqlList") AddSqlList(location);
        else if (kind == "Calc") AddCalcField(location);
        else if (kind == "Label") AddTextLabel(location);
        else if (kind == "Input") AddVariableField(location, InputKind.自動);
    }

    /// <summary>
    /// 加入自建欄位：不對應資料表（沒連線、沒有單頭也可以加），執行時一直可以輸入、不存檔，
    /// SQL 用 @變數名稱 取它的值（例如當 SQL 清單、自訂查詢的參數）；kind = 輸入方式（日期選擇、下拉選單…）
    /// </summary>
    private void AddVariableField(Point location, InputKind kind)
    {
        var (name, tip, minWidth) = kind == InputKind.自動 ? ("自建欄位", "", 0) : KindInfo(kind);
        string prefix = kind == InputKind.自動 ? "參數" : name;
        int n = 1;
        var used = new HashSet<string>(UsedFieldNames(), StringComparer.OrdinalIgnoreCase);
        while (used.Contains($"{prefix}{n}")) n++;
        var field = new FieldDefinition
        {
            Column = $"{prefix}{n}",
            DataType = kind switch { InputKind.日期選擇 => "date", InputKind.勾選框 => "bit", _ => "nvarchar" },
            MaxLength = -1,
            IsNullable = true,
            IsCalculated = true,                                     // 不是資料表的欄位：不查詢、不存檔、不當條件
            IsVariable = true,                                       // 但一直可以輸入
            InputType = kind,
            Label = name,
            X = location.X,
            Y = location.Y,
            Width = Math.Max(160, minWidth),
        };
        def.Fields.Add(field);
        SelectBox(AddNewFieldBox(field));
        ApplyCanvasSize();
        UpdateStatus($"已加入{name}「{field.Column}」：在屬性面板改「標籤」與「變數名稱」，SQL 用 @{field.Column} 取它的值"
                     + (tip == "" ? "" : "；" + tip));
    }

    /// <summary>加入計算欄位：不對應資料表的欄位，依公式（畫面欄位、數字做加減乘除）算出來顯示，不會存檔</summary>
    private void AddCalcField(Point location)
    {
        using var dlg = new FormulaDialog(null, def.Fields);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        int n = 1;
        var used = new HashSet<string>(UsedFieldNames(), StringComparer.OrdinalIgnoreCase);
        while (used.Contains($"計算{n}")) n++;
        var field = new FieldDefinition
        {
            Column = $"計算{n}",
            DataType = "decimal",
            IsNullable = true,
            NoEntry = true,                                          // 只顯示，不寫回資料庫
            IsCalculated = true,
            Formula = dlg.Formula == "" ? null : dlg.Formula,
            Label = "計算欄位",
            X = location.X,
            Y = location.Y,
            Width = 120,
        };
        def.Fields.Add(field);
        SelectBox(AddNewFieldBox(field));
        ApplyCanvasSize();
        UpdateStatus("已加入計算欄位：在屬性面板改「標籤」；要改公式按「公式」右邊的「…」");
    }

    /// <summary>
    /// 加入文字標籤：只顯示文字（屬性面板的「標籤」），不對應資料表；有「變數名稱」，
    /// 下拉選單、按鈕的 SQL「回傳對應」寫「變數名稱=SQL 欄位」就能把查出來的值顯示在這裡
    /// </summary>
    private void AddTextLabel(Point location)
    {
        int n = 1;
        var used = new HashSet<string>(UsedFieldNames(), StringComparer.OrdinalIgnoreCase);
        while (used.Contains($"標籤{n}")) n++;
        var field = new FieldDefinition
        {
            Column = $"標籤{n}",
            DataType = "nvarchar",
            IsNullable = true,
            NoEntry = true,                                          // 只顯示，不寫回資料庫
            IsCalculated = true,                                     // 不是資料表的欄位：不查詢、不存檔、不當條件
            InputType = InputKind.文字標籤,
            Label = "文字",
            LabelWidth = 0,
            X = location.X,
            Y = location.Y,
            Width = 120,
        };
        def.Fields.Add(field);
        SelectBox(AddBox(field));
        ApplyCanvasSize();
        UpdateStatus($"已加入文字標籤「{field.Column}」：在屬性面板改「標籤」（顯示的文字）與「變數名稱」");
    }

    /// <summary>加入 SQL 清單：資料來自自己寫的 SELECT（唯讀），可以用 @單頭欄位，切換單頭時重查</summary>
    private void AddSqlList(Point location)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            MessageBox.Show("請先連線資料庫，再加入 SQL 清單。", "提醒");
            return;
        }
        var grid = new GridDefinition
        {
            Title = "SQL 清單",
            X = location.X,
            Y = location.Y,
            Width = Math.Max(400, def.Width - location.X - 20),
            Height = 200,
        };
        using var dlg = new SqlListDialog(grid, connectionString, MasterColumnNames());
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        def.Grids.Add(grid);
        SelectBox(AddGridBox(grid));
        ApplyCanvasSize();
        UpdateStatus("已加入 SQL 清單：點一下可以修改 SQL 與欄位");
    }

    /// <summary>單頭的欄位名稱（畫面上的欄位 + 單頭資料表的欄位）</summary>
    private List<string> MasterColumnNames() =>
        def.Fields.Select(f => f.Column).Concat(defTableColumns.Select(c => c.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>工具箱元件的名稱、加入後的提示、輸入框預設寬度（加入下拉選單、日期選擇、勾選框、選項按鈕共用）</summary>
    internal static (string Name, string Tip, int MinWidth) KindInfo(InputKind kind) => kind switch
    {
        InputKind.日期選擇 => ("日期選擇", "文字、數字欄位存日期時，在屬性面板設定「日期格式」（沒填 = yyyyMMdd）", 150),
        InputKind.勾選框 => ("勾選框", "非 bit 欄位請在屬性面板設定「勾選時的值」「取消時的值」", 30),
        InputKind.選項按鈕 => ("選項按鈕", "在屬性面板設定「固定選項」或「選項 SQL」；選項多時請加大輸入框寬度或高度", 240),
        _ => ("下拉選單", "在屬性面板設定「固定選項」或「選項 SQL」", 0),
    };

    /// <summary>加入按鈕；文字、動作在右邊屬性面板設定</summary>
    private void AddButton(Point location)
    {
        var button = new ButtonDefinition { X = location.X, Y = location.Y };
        def.Buttons.Add(button);
        SelectBox(AttachBox(new ButtonBox(button)));
        ApplyCanvasSize();
        UpdateStatus("已加入按鈕：在右邊屬性面板設定「文字」和「動作」");
    }

    /// <summary>加入下拉選單、日期選擇、勾選框、選項按鈕：先選要對應單頭的哪個欄位，再把那個欄位設成對應的輸入方式</summary>
    private void AddKindField(Point location, InputKind kind)
    {
        var (name, tip, minWidth) = KindInfo(kind);
        if (def.TableName == null)
        {
            AddVariableField(location, kind);        // 還沒有單頭（或沒連線）：建自建欄位，可以當 SQL 的參數
            return;
        }
        var columns = (defTableColumns.Count > 0 ? defTableColumns : GetColumnsCached(def.TableSchema, def.TableName) ?? new List<ColumnInfo>())
            .Where(c => def.Fields.All(f => !f.Column.Equals(c.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (columns.Count == 0)
        {
            MessageBox.Show($"單頭資料表的欄位都已經放在畫面上了。要改成{name}，請點選該欄位，在屬性面板把「輸入方式」改成「{name}」。", "提醒");
            return;
        }
        using var dlg = new ColumnPickDialog($"{name}：{def.TableName}", columns);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        AddField(new ColumnDragData { Schema = def.TableSchema, Table = def.TableName, Column = dlg.SelectedColumn }, location);
        var field = def.Fields.LastOrDefault(f => f.Column == dlg.SelectedColumn.Name);
        if (field == null) return;
        field.InputType = kind;
        field.Width = Math.Max(field.Width, minWidth);
        canvas.Controls.OfType<FieldBox>().First(b => b.Field == field).RefreshFromModel();
        propertyGrid.Refresh();
        UpdateStatus($"已加入{name}：{tip}");
    }

    // ================= 單身 Grid =================

    /// <summary>
    /// 把整個資料表拖到畫面上產生 Grid，預設放入全部欄位：
    /// 拖的是單頭自己的資料表 → 單頭清單（列出查詢結果，點選切換單頭）；
    /// 拖的是其他資料表 → 單身（可以放好幾個），並自動推測關聯欄位；
    /// 還沒有單頭時（空白畫面）→ 這個資料表就當單頭，產生單頭清單（之後可以再拖欄位上來當查詢條件）
    /// </summary>
    private void AddGrid(TableDragData data, Point location)
    {
        if (def.TableName == null)
        {
            if (GetColumnsCached(data.Schema, data.Table) == null) return;
            SetMasterTable(data.Schema, data.Table);
        }
        bool isMasterList = def.TableSchema == data.Schema && def.TableName == data.Table;
        if (isMasterList && def.Grids.Any(g => !g.IsSqlList && g.IsMasterList))
        {
            MessageBox.Show("畫面上已經有單頭清單 Grid 了。", "提醒");
            return;
        }
        var gridColumns = GetColumnsCached(data.Schema, data.Table);
        if (gridColumns == null) return;
        var masterColumns = defTableColumns.Count > 0 ? defTableColumns : GetColumnsCached(def.TableSchema, def.TableName) ?? new List<ColumnInfo>();

        var grid = new GridDefinition
        {
            IsMasterList = isMasterList,
            TableSchema = data.Schema,
            TableName = data.Table,
            Title = data.Table,
            LinkText = isMasterList ? "" : GuessLinks(masterColumns, gridColumns),
            X = location.X,
            Y = location.Y,
            Width = Math.Max(400, def.Width - location.X - 20),
            Height = 200,
            Columns = gridColumns.Select(c => new GridColumnDefinition
            {
                Column = c.Name,
                DataType = c.DataType,
                MaxLength = c.MaxLength,
                IsNullable = c.IsNullable,
                IsIdentity = c.IsIdentity,
                IsKey = c.IsPrimaryKey,
                Header = string.IsNullOrWhiteSpace(c.Description) ? c.Name : c.Description,
                Width = Math.Clamp(TypeHelper.SuggestWidth(c), 60, 200),
                NoEntry = c.IsIdentity,
            }).ToList(),
        };
        // 單頭清單也列出單頭 JOIN 帶進來的欄位
        if (isMasterList) grid.Columns.AddRange(def.Fields.Where(f => f.IsJoin).Select(ToListColumn));
        def.Grids.Add(grid);
        SelectBox(AddGridBox(grid));
        ApplyCanvasSize();
        UpdateStatus(isMasterList ? "已加入單頭清單 Grid：使用者查詢後會列出結果（畫面上沒有單頭欄位時，打開就列出資料），雙擊一列開啟編輯視窗"
                   : grid.Links.Count == 0 ? "推測不出關聯欄位，請點一下 Grid 設定"
                   : $"已自動帶入關聯欄位（請確認是否正確）：{grid.LinkText}");
    }

    /// <summary>
    /// 推測單頭、單身的關聯欄位（只用單頭主鍵；單頭沒有主鍵時用全部欄位）：
    /// 1. 同名欄位，例如 單號 = 單號；
    /// 2. 找不到同名時，用鼎新的命名規則：兩碼表代號 + 三碼流水號，例如 SFCTA.TA001 = SFCTB.TB001
    /// </summary>
    internal static string GuessLinks(List<ColumnInfo> masterColumns, List<ColumnInfo> detailColumns)
    {
        var masterKeys = masterColumns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
        var candidates = masterKeys.Count > 0 ? masterKeys : masterColumns.Select(c => c.Name).ToList();

        var sameName = candidates.Where(n => detailColumns.Any(d => d.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                                 .Select(n => $"{n}={detailColumns.First(d => d.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Name}")
                                 .ToList();
        if (sameName.Count > 0) return string.Join(", ", sameName);

        static bool IsErpName(string n) => n.Length == 5 && char.IsLetter(n[0]) && char.IsLetter(n[1]) && n[2..].All(char.IsDigit);
        var erpLinks = new List<string>();
        foreach (var m in candidates.Where(IsErpName))
        {
            var d = detailColumns.FirstOrDefault(c => IsErpName(c.Name) && c.Name[2..] == m[2..]
                                                    && !c.Name[..2].Equals(m[..2], StringComparison.OrdinalIgnoreCase));
            if (d != null) erpLinks.Add($"{m}={d.Name}");
        }
        return string.Join(", ", erpLinks);
    }

    /// <summary>開啟單身欄位設定：勾選要顯示的欄位、改標題寬度、設定關聯欄位</summary>
    private void EditGridColumns(GridBox box)
    {
        if (box == null)
        {
            MessageBox.Show("畫面上還沒有單身 Grid。把左邊整個資料表拖到畫面上就會產生。", "提醒");
            return;
        }
        if (box.GridDef.IsSqlList)
        {
            using var sqlDialog = new SqlListDialog(box.GridDef, connectionString, MasterColumnNames(), allowLayout: true, screenFont: def.ScreenFont(Font));
            if (sqlDialog.ShowDialog(this) != DialogResult.OK) return;
            box.RefreshFromModel();
            propertyGrid.Refresh();
            UpdateStatus();
            return;
        }
        var masterColumns = def.Fields.Select(f => f.Column)
            .Concat(defTableColumns.Select(c => c.Name)).Distinct().ToList();
        // 版面設計器的「檔案 → 儲存」直接存這個畫面定義檔；畫面字型給版面設計器預覽用
        // 單頭清單的 JOIN 加在單頭主查詢上（畫面的單頭 JOIN），帶進來的欄位名稱不能跟單頭欄位重複
        // 不用 ShowDialog：開著的時候還可以切到其他畫面的設計視窗對照；同一個 Grid 只開一個
        if (gridDialogs.TryGetValue(box.GridDef, out var open))
        {
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            open.Activate();
            return;
        }
        var dlg = new GridColumnsDialog(box.GridDef, masterColumns, connectionString, saveForm: () => SaveForm(false), screenFont: def.ScreenFont(Font),
                                        masterList: box.GridDef.IsMasterList ? (def, UsedFieldNames()) : null);
        gridDialogs[box.GridDef] = dlg;
        dlg.FormClosed += (s, e) =>
        {
            gridDialogs.Remove(box.GridDef);
            if (dlg.DialogResult != DialogResult.OK || IsDisposed) return;
            box.RefreshFromModel();
            propertyGrid.Refresh();
            UpdateStatus();
        };
        dlg.Show(this);
    }

    /// <summary>開著的單身欄位設定視窗（key = Grid）</summary>
    private readonly Dictionary<GridDefinition, GridColumnsDialog> gridDialogs = new();

    /// <summary>
    /// 在欄位上按下滑鼠：按住 Ctrl 是加選 / 取消選取；
    /// 沒按 Ctrl 時，點到未選取的欄位就改成只選它，點到已選取的欄位則保留多選，準備一起移動
    /// </summary>
    private void OnBoxPressed(DesignBox box)
    {
        if (ModifierKeys.HasFlag(Keys.Control))
        {
            SetSelection(selection.Contains(box) ? selection.Where(b => b != box).ToList() : selection.Append(box).ToList());
            dragStarts = null;
            return;
        }
        if (!selection.Contains(box)) SelectBox(box);
        dragStarts = selection.ToDictionary(b => b, b => b.ModelLocation);
    }

    /// <summary>所有選取的欄位一起移動；位移對齊格線，且最左、最上的欄位不會被拖出畫面</summary>
    private void MoveSelection(DesignBox lead, Size delta)
    {
        if (dragStarts == null || dragStarts.Count == 0) return;
        int dx = (int)Math.Round(delta.Width / (double)DesignBox.Grid) * DesignBox.Grid;
        int dy = (int)Math.Round(delta.Height / (double)DesignBox.Grid) * DesignBox.Grid;
        // 靠近其他元件時自動貼齊（以滑鼠拖的那個元件為準）
        if (dragStarts.TryGetValue(lead, out var leadStart))
            (dx, dy) = AlignHelper.Magnetize(lead, leadStart, dx, dy,
                canvas.Controls.OfType<DesignBox>().Where(b => !dragStarts.ContainsKey(b) && b is not GridBox { IsDocked: true }));
        dx = Math.Max(dx, -dragStarts.Values.Min(p => p.X));
        dy = Math.Max(dy, -dragStarts.Values.Min(p => p.Y));
        foreach (var (box, start) in dragStarts)
            box.SetModelLocation(start.X + dx, start.Y + dy);
    }

    /// <summary>只選取這一個欄位；null = 全部取消選取</summary>
    private void SelectBox(DesignBox box) => SetSelection(box == null ? Array.Empty<DesignBox>() : new[] { box });

    private void SetSelection(IEnumerable<DesignBox> boxes)
    {
        var list = boxes.Distinct().ToList();
        foreach (var b in selection) b.IsSelected = false;
        selection.Clear();
        selection.AddRange(list);
        foreach (var b in selection) b.IsSelected = true;

        // 欄位屬性的「所屬資料表」：選到的是資料表欄位才有值（計算欄位等沒有，屬性面板就不顯示）
        foreach (var f in selection.Select(b => b.Model).OfType<FieldDefinition>())
            f.OwnerTable = def.TableOf(f);

        // 按鈕「帶回到 Grid」的選項：單身 Grid
        ReturnGridConverter.Columns = def.Grids.Where(g => !g.IsMasterList && !g.IsSqlList && !string.IsNullOrWhiteSpace(g.TableName))
            .GroupBy(g => g.TableName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Columns.Where(c => !c.IsJoin && !c.IsCustom && !c.IsIdentity).Select(c => c.Column).ToList(),
                          StringComparer.OrdinalIgnoreCase);
        // 屬性面板：沒選欄位顯示畫面本身；選一個顯示它；選多個時只列共同屬性，改了會套用到全部
        if (selection.Count == 0) propertyGrid.SelectedObject = def;
        else if (selection.Count == 1) propertyGrid.SelectedObject = selection[0].Model;
        else propertyGrid.SelectedObjects = selection.Select(b => b.Model).ToArray();

        if (selection.Count > 0)
            ActiveControl = null;      // 讓焦點離開篩選框等輸入框，Delete 鍵才會刪欄位而不是刪文字
        if (selection.Count > 1) UpdateStatus($"已選取 {selection.Count} 個欄位");
    }

    private void RemoveSelectedField()
    {
        if (selection.Count == 0)
        {
            MessageBox.Show("請先點選畫面上要移除的欄位。", "提醒");
            return;
        }
        foreach (var box in selection.ToList())
        {
            if (box is FieldBox fb) def.Fields.Remove(fb.Field);
            if (box is GridBox gb) def.Grids.Remove(gb.GridDef);
            if (box is ButtonBox bb) def.Buttons.Remove(bb.ButtonDef);
            canvas.Controls.Remove(box);
            box.Dispose();
        }
        selection.Clear();
        SelectBox(null);
        if (def.Fields.Count == 0 && def.Grids.Count == 0)
        {
            // 單頭欄位、單身都移除了，畫面可以改綁別的資料表
            def.TableSchema = null;
            def.TableName = null;
            def.Joins.Clear();
            defTableColumns = new List<ColumnInfo>();
        }
        UpdateStatus();
    }

    /// <summary>畫面大小至少要容納所有欄位</summary>
    /// <summary>用顏色挑選器改畫面底色</summary>
    private void PickBackColor()
    {
        using var dlg = new ColorDialog { Color = ColorText.BackOrDefault(def.BackColor), FullOpen = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetCanvasBackColor(dlg.Color);
    }

    private void SetCanvasBackColor(Color color)
    {
        def.BackColor = color;
        ApplyCanvasSize();
        propertyGrid.Refresh();                            // 屬性面板的「背景色」跟著更新
    }

    private void ApplyCanvasSize()
    {
        Size min = MinCanvasSize();
        def.Width = Math.Max(def.Width, min.Width);
        def.Height = Math.Max(def.Height, min.Height);
        canvas.Size = new Size(def.Width, def.Height);
        Color back = ColorText.BackOrDefault(def.BackColor);
        Font font = def.ScreenFont(Font);
        if (canvas.BackColor != back || !canvas.Font.Equals(font))
        {
            canvas.BackColor = back;
            canvas.Font = font;                            // 畫面字型：欄位、Grid、按鈕示意都跟著
            foreach (var box in canvas.Controls.OfType<FieldBox>()) box.RefreshFromModel();   // 標籤顏色、高度跟著底色與字型
        }
        LayoutDockedGrids();
        canvas.Invalidate();                               // 重畫右下角的拖曳格紋
    }

    /// <summary>設計時停靠 Grid 的下邊、右邊各留一點空間，畫面的邊緣才抓得到（不然會被 Grid 蓋住，沒辦法拖曳延伸）</summary>
    private const int DockGap = 8;

    /// <summary>停靠在下方的 Grid：寬度 = 畫面寬度，由下往上排（先放的在最下面，跟執行時一樣）</summary>
    private void LayoutDockedGrids()
    {
        int bottom = canvas.ClientSize.Height - DockGap;
        foreach (var box in DockedGridBoxes())
        {
            bottom -= box.GridDef.Height;
            box.GridDef.X = 0;
            box.GridDef.Y = bottom;
            box.GridDef.Width = canvas.ClientSize.Width - DockGap;
            box.RefreshFromModel();
        }
    }

    private IEnumerable<GridBox> DockedGridBoxes() =>
        canvas.Controls.OfType<GridBox>().Where(b => b.IsDocked).OrderBy(b => def.Grids.IndexOf(b.GridDef));

    /// <summary>
    /// 畫面最小大小：要容納所有沒停靠的元件，高度再加上下方停靠 Grid 的高度；不小於 200 × 120。
    /// 停靠的 Grid 位置跟著畫面大小走，不能拿來算最小值，不然畫面會越長越大
    /// </summary>
    private Size MinCanvasSize()
    {
        int w = 200, h = 0;
        foreach (var box in canvas.Controls.OfType<DesignBox>().Where(b => b is not GridBox { IsDocked: true }))
        {
            w = Math.Max(w, box.Right + 20);
            h = Math.Max(h, box.Bottom + 20);
        }
        var docked = DockedGridBoxes().ToList();
        if (docked.Count > 0) h += docked.Sum(b => b.GridDef.Height) + DockGap;
        return new Size(w, Math.Max(h, 120));
    }

    // ================= 拖曳畫面的右邊、下邊、右下角調整大小 =================

    private readonly CanvasResizer canvasResizer;

    // 圈選：從按下的位置拉出選取框，放開時選取框內（含碰到框）的欄位
    private SelectionBand band;
    private bool bandAdditive;                             // 按住 Ctrl 圈選 = 加選，不清掉原本的選取

    private void OnCanvasMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (canvasResizer.TryStart(e)) return;             // 抓到邊緣 = 調整畫面大小
        bandAdditive = ModifierKeys.HasFlag(Keys.Control);
        if (!bandAdditive) SelectBox(null);                // 點空白處：屬性面板改顯示畫面本身
        band ??= new SelectionBand(canvas);
        band.Begin(e.Location);
    }

    private void OnCanvasMouseMove(MouseEventArgs e)
    {
        if (canvasResizer.Active)
        {
            canvasResizer.Move(e);
            return;
        }
        if (band is { Active: true })
        {
            band.Move(e.Location);
            return;
        }
        canvasResizer.Move(e);                             // 沒在拖曳時：滑鼠移到邊緣換成調整大小的游標
    }

    private void OnCanvasMouseUp()
    {
        if (canvasResizer.End())
        {
            propertyGrid.Refresh();                        // 屬性面板的寬度、高度跟著更新
            return;
        }
        if (band is not { Active: true }) return;
        Rectangle rect = band.End();
        if (rect.IsEmpty) return;                          // 只是點一下，沒有拉框
        var hit = canvas.Controls.OfType<DesignBox>().Where(b => b.Bounds.IntersectsWith(rect));
        SetSelection(bandAdditive ? selection.Concat(hit) : hit);
    }

    private void UpdateStatus(string message = null)
    {
        var notes = new List<string>();
        if (message != null) notes.Add(message);
        if (def.TableName != null)
        {
            notes.Add($"資料表：{def.TableSchema}.{def.TableName}");
            var missing = defTableColumns.Where(c => c.IsRequiredOnInsert && def.Fields.All(f => f.Column != c.Name)).Select(c => c.Name).ToList();
            if (missing.Count > 0) notes.Add("注意：這些必填欄位沒放到畫面上，新增資料會失敗：" + string.Join(", ", missing));
            if (def.MasterKeys.Count == 0) notes.Add("注意：單頭欄位與單頭清單都沒有主鍵，使用者只能新增，不能修改、刪除");
            foreach (var f in def.Fields.Where(f => f.HasFormula))
            {
                var others = def.Fields.Where(x => x != f).Select(x => x.Column);
                string error = DateFormula.IsDateField(f) ? DateFormula.Check(f.Formula, others) : Formula.Check(f.Formula, others);
                if (error != null) notes.Add($"注意：「{f.Label}」的{error}");
            }
            foreach (var g in def.Grids.Where(g => !g.IsMasterList && !g.IsSqlList))
            {
                if (g.Links.Count == 0) notes.Add($"注意：單身 {g.TableName} 沒有設定關聯欄位");
                if (g.KeyColumns.Count == 0) notes.Add($"注意：單身 {g.TableName} 沒有主鍵，只能新增明細，不能修改、刪除");
            }
        }
        lblStatus.Text = string.Join("　｜　", notes);
    }

    // ================= 檔案 =================

    private void NewForm()
    {
        def = new FormDefinition { DatabaseType = databaseType, ConnectionString = connectionString };
        defTableColumns = new List<ColumnInfo>();
        currentFilePath = null;
        ClearCanvas();
        SelectBox(null);
        ApplyCanvasSize();
        UpdateStatus();
        history?.Reset();
        MarkSaved();
        publishedJson = SysContext.Active ? "" : null;    // 新畫面還沒發布過
    }

    /// <summary>目前的畫面定義當成「已存檔」的狀態（關閉時不用提醒）</summary>
    private void MarkSaved() => savedJson = def.ToJson();

    /// <summary>系統上已發布的版本（比對用的 JSON）；"" = 還沒發布過；null = 不用比（沒登入系統）</summary>
    private string publishedJson;

    /// <summary>比對發布用的 JSON：標題照發布時的規則（沒改過標題用檔名）</summary>
    private string PublishComparable(FormDefinition form)
    {
        string key = currentFilePath == null ? null : Path.GetFileNameWithoutExtension(currentFilePath);
        if (key == null) return form.ToJson();
        var copy = FormDefinition.FromJson(form.ToJson());
        copy.Title = PublishTitle(copy, key);
        return copy.ToJson();
    }

    /// <summary>開檔後：讀系統上已發布的同名畫面，之後關閉時比對有沒有發布過最新版</summary>
    private void LoadPublishedBaseline()
    {
        publishedJson = null;
        if (!SysContext.Active || currentFilePath == null) return;
        try
        {
            string content = SysDb.LoadContent(SysContext.Connection, Path.GetFileNameWithoutExtension(currentFilePath));
            publishedJson = content == null ? "" : PublishComparable(FormDefinition.FromJson(content));
        }
        catch (Exception)
        {
            publishedJson = null;                          // 讀不到系統資料庫就不比
        }
    }

    /// <summary>已存檔，但跟系統上發布的版本不一樣（或還沒發布過）</summary>
    private bool HasUnpublishedChanges =>
        SysContext.Active && publishedJson != null && (def.Fields.Count > 0 || def.Grids.Count > 0 || def.Buttons.Count > 0)
        && PublishComparable(def) != publishedJson;

    /// <summary>畫面定義跟上次開啟、存檔時不一樣（空白的新畫面不算）</summary>
    private bool HasUnsavedChanges =>
        savedJson != null && def.ToJson() != savedJson && (def.Fields.Count > 0 || def.Grids.Count > 0 || def.Buttons.Count > 0);

    /// <summary>
    /// 關閉畫面設計前：有沒存的修改就問「儲存並發布 / 儲存 / 不儲存 / 取消」（沒登入系統時沒有發布）。
    /// 回傳 false = 不要關閉（取消，或存檔、發布失敗）
    /// </summary>
    private bool ConfirmClose()
    {
        bool unsaved = HasUnsavedChanges;
        bool unpublished = !unsaved && HasUnpublishedChanges;
        if (!unsaved && !unpublished) return true;
        var publish = new TaskDialogButton(unsaved ? "儲存並發布" : "發布") { Visible = SysContext.Active };
        var save = new TaskDialogButton("儲存") { Visible = unsaved };
        var discard = new TaskDialogButton(unsaved ? "不儲存" : "不發布");
        var page = new TaskDialogPage
        {
            Caption = "畫面設計",
            Heading = unsaved ? $"「{def.Title ?? "新畫面"}」有修改還沒存檔"
                    : publishedJson == "" ? $"「{def.Title ?? "新畫面"}」已存檔，但還沒發布到系統"
                    : $"「{def.Title ?? "新畫面"}」已存檔，但系統上還是舊版（還沒發布）",
            Text = unpublished ? "使用者看到的還是系統上發布的版本。要現在發布嗎？"
                 : SysContext.Active ? "關閉前要先儲存嗎？「儲存並發布」會存檔後發布到系統，使用者馬上看得到最新版。"
                 : "關閉前要先儲存嗎？",
            Icon = TaskDialogIcon.Warning,
            Buttons = { publish, save, discard, TaskDialogButton.Cancel },
            DefaultButton = SysContext.Active ? publish : save,
        };
        var answer = TaskDialog.ShowDialog(this, page);
        if (answer == discard) return true;
        if (answer == save) return SaveForm(false);
        if (answer == publish) return Publish();
        return false;
    }

    private void ClearCanvas()
    {
        foreach (var box in canvas.Controls.OfType<DesignBox>().ToList()) box.Dispose();
        canvas.Controls.Clear();
    }

    /// <summary>把畫面上的元件依定義重新建立（開啟檔案、復原 / 取消復原）</summary>
    private void BuildCanvas()
    {
        foreach (var f in def.Fields) AddBox(f);
        foreach (var g in def.Grids) AddGridBox(g);
        foreach (var b in def.Buttons) AttachBox(new ButtonBox(b));
        SelectBox(null);
        ApplyCanvasSize();
    }

    /// <summary>復原 / 取消復原：把畫面定義換成快照的內容，重建畫面上的元件</summary>
    private void RestoreSnapshot(string json)
    {
        var restored = FormDefinition.FromJson(json);
        restored.SourcePath = def.SourcePath;
        bool tableChanged = !string.Equals(restored.TableName, def.TableName, StringComparison.OrdinalIgnoreCase)
                         || !string.Equals(restored.TableSchema, def.TableSchema, StringComparison.OrdinalIgnoreCase);
        ClearCanvas();
        def = restored;
        BuildCanvas();
        if (tableChanged) ReloadDefTableColumns();
    }

    private void OpenForm()
    {
        using var dlg = new OpenFileDialog { Filter = "畫面定義 (*.json)|*.json", InitialDirectory = EnsureFolder() };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        LoadFile(dlg.FileName);
    }

    /// <summary>
    /// 主選單「系統管理 → 畫面設計」：直接打開選單上選的畫面。
    /// 優先讀本機上次編輯的 json（Forms 資料夾裡同名的檔案）；本機沒有就讀系統上已發布的版本；
    /// 兩邊都有、系統上的比較新（例如別人發布過）時，先問要用哪一個
    /// </summary>
    public void OpenForEditing(string formKey)
    {
        string path = LocalFileOf(formKey);
        var published = SysContext.Active
            ? SysDb.LoadPublished(SysContext.Connection, "form").FirstOrDefault(p => p.FormKey.Equals(formKey, StringComparison.OrdinalIgnoreCase))
            : null;
        if (!File.Exists(path))
        {
            if (published != null) LoadPublishedKey(formKey);
            else MessageBox.Show($"找不到畫面「{formKey}」：本機沒有 {path}，系統上也還沒發布。", "畫面設計");
            return;
        }
        if (published != null && published.PublishedAt > File.GetLastWriteTime(path).AddMinutes(1))
        {
            var answer = MessageBox.Show(
                $"系統上的「{formKey}」（第 {published.Version} 版，{published.PublishedBy} {published.PublishedAt:yyyy/MM/dd HH:mm} 發布）比本機的檔案新"
                + $"（{File.GetLastWriteTime(path):yyyy/MM/dd HH:mm} 存檔）。{Environment.NewLine}{Environment.NewLine}"
                + "要用系統上的版本嗎？（選「否」用本機的檔案）", "畫面設計", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.Yes)
            {
                LoadPublishedKey(formKey);
                return;
            }
        }
        LoadFile(path);
    }

    /// <summary>
    /// 畫面代號在本機的畫面定義檔：Forms 資料夾（含子資料夾）裡同檔名的檔案，有好幾個用最新存檔的；
    /// 都沒有就用 Forms 資料夾底下的「代號.json」（新檔）
    /// </summary>
    private static string LocalFileOf(string formKey)
    {
        string folder = EnsureFolder();
        try
        {
            var found = Directory.EnumerateFiles(folder, formKey + ".json", SearchOption.AllDirectories)
                                 .Where(f => Path.GetFileNameWithoutExtension(f).Equals(formKey, StringComparison.OrdinalIgnoreCase))
                                 .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
            if (found != null) return found;
        }
        catch (Exception)
        {
            // 子資料夾讀不到就只用預設位置
        }
        return Path.Combine(folder, formKey + ".json");
    }

    /// <summary>開啟本機的畫面定義檔</summary>
    private void LoadFile(string path)
    {
        try
        {
            NewForm();
            def = FormDefinition.Load(path);
            currentFilePath = path;
            if (!string.IsNullOrWhiteSpace(def.ConnectionString)) SetConnection(def.ConnectionString, def.DatabaseType);
            BuildCanvas();
            ReloadDefTableColumns();
            history.Reset();
            MarkSaved();
            LoadPublishedBaseline();
            UpdateStatus("已開啟 " + Path.GetFileName(currentFilePath));
            AutoConnect("已開啟 " + Path.GetFileName(currentFilePath));
        }
        catch (Exception ex)
        {
            MessageBox.Show("開啟失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// 發布到系統：先存檔，再把畫面定義（代號 = 檔名）和按鈕用到的列印樣板寫進系統資料庫。
    /// 「開啟畫面」按鈕指向的畫面（包含那些畫面再開啟的畫面）在本機有畫面定義檔的，問過後一併發布；
    /// 那些畫面在別的畫面設計視窗開著、還有沒存的修改時，一併發布前先幫它存檔（發布的才是最新版）
    /// </summary>
    /// <summary>回傳 true = 存檔並發布成功</summary>
    private bool Publish()
    {
        if (!SysContext.Active) return false;
        if (!SaveForm(false) || currentFilePath == null || !File.Exists(currentFilePath)) return false;
        string key = Path.GetFileNameWithoutExtension(currentFilePath);
        try
        {
            var cs = SysContext.Connection;
            var notes = new List<string>();
            // 這個畫面底下會開到的其他畫面（一層一層找下去，不重複）
            var related = RelatedForms(def, currentFilePath, new List<string>());
            var unsaved = related.Select(r => (r.Key, Designer: OpenDesignerOf(r.Path))).Where(x => x.Designer is { HasUnsavedChanges: true }).ToList();
            bool withRelated = related.Count > 0 &&
                MessageBox.Show($"這個畫面的按鈕會開啟下列畫面，要一併發布嗎？{Environment.NewLine}{Environment.NewLine}"
                                + string.Join(Environment.NewLine, related.Select(r => $"　{r.Def.Title ?? r.Key}（{r.Key}）"
                                                                                      + (unsaved.Any(u => u.Key == r.Key) ? "　← 設計中還沒存檔，會先儲存" : "")))
                                + $"{Environment.NewLine}{Environment.NewLine}是 = 全部儲存並發布（用本機的畫面定義檔與列印樣板）；否 = 只發布這個畫面",
                                "發布", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            if (withRelated && unsaved.Count > 0)
            {
                // 先存檔（存失敗就不發布，免得發布出舊版），存完重找一次：剛存的畫面可能又多開了別的畫面
                foreach (var (relatedKey, designer) in unsaved)
                {
                    if (!designer.SaveForm(false))
                    {
                        MessageBox.Show($"畫面「{relatedKey}」存檔失敗，這次沒有發布。", "發布", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                }
                related = RelatedForms(def, currentFilePath, notes);
            }
            else
            {
                RelatedForms(def, currentFilePath, notes);                  // 只收集「找不到畫面定義檔」之類的提醒
            }
            if (!withRelated)
                notes.AddRange(unsaved.Select(u => $"畫面「{u.Key}」在畫面設計裡還有沒存的修改，沒有儲存也沒有發布"));

            int version = PublishOne(cs, key, def, currentFilePath, notes);
            var done = new List<string> { $"「{PublishTitle(def, key)}」（{key}）第 {version} 版" };
            if (withRelated)
            {
                var system = SysDb.LoadPublished(cs, "form").ToDictionary(p => p.FormKey, StringComparer.OrdinalIgnoreCase);
                foreach (var r in related)
                {
                    // 系統上的版本比本機檔案新（例如剛從別的視窗發布過）：不要用舊檔蓋回去
                    if (system.TryGetValue(r.Key, out var onSystem) && onSystem.PublishedAt > File.GetLastWriteTime(r.Path).AddMinutes(1))
                    {
                        notes.Add($"畫面「{r.Def.Title ?? r.Key}」（{r.Key}）系統上的第 {onSystem.Version} 版（{onSystem.PublishedAt:yyyy/MM/dd HH:mm}）比本機檔案 {r.Path} 新，沒有覆蓋");
                        continue;
                    }
                    done.Add($"「{PublishTitle(r.Def, r.Key)}」（{r.Key}）第 {PublishOne(cs, r.Key, r.Def, r.Path, notes)} 版");
                    if (OpenDesignerOf(r.Path) is { } designer) designer.publishedJson = designer.PublishComparable(designer.def);   // 那個設計視窗關閉時不用再問要不要發布
                }
            }
            else if (related.Count > 0)
            {
                var published = SysDb.LoadPublished(cs, "form").Select(p => p.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
                notes.AddRange(related.Where(r => !published.Contains(r.Key)).Select(r => $"畫面「{r.Def.Title ?? r.Key}」（{r.Key}）還沒發布，按鈕會開不起來"));
            }
            UpdateStatus($"已發布 {done.Count} 個畫面：" + string.Join("、", done));
            publishedJson = PublishComparable(def);        // 系統上現在是最新版
            string placed = null;
            try
            {
                placed = PlaceInMenu?.Invoke(key, PublishTitle(def, key));          // 從資料夾「新增表單」開的：放進那個資料夾
            }
            catch (Exception ex)
            {
                notes.Add("放進選單失敗：" + ex.Message);
            }
            MessageBox.Show("已發布：" + Environment.NewLine + string.Join(Environment.NewLine, done.Select(x => "　" + x)) + Environment.NewLine + Environment.NewLine
                            + (placed != null
                                ? $"已放進選單的「{placed}」。請在「使用者、角色與權限」設定哪些角色可以用。"
                                : "第一次發布的畫面，請到「選單管理」放進選單（只從按鈕開啟的畫面不用），並在「使用者、角色與權限」設定哪些角色可以用。")
                            + (notes.Count > 0 ? Environment.NewLine + Environment.NewLine + "注意：" + Environment.NewLine + string.Join(Environment.NewLine, notes.Distinct()) : ""),
                            "發布");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("發布失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>正在別的畫面設計視窗裡編輯這個畫面定義檔的視窗（沒有 = null）</summary>
    private DesignerForm OpenDesignerOf(string path) =>
        Application.OpenForms.OfType<DesignerForm>().FirstOrDefault(f => f != this && !f.IsDisposed && f.currentFilePath != null
                                                                          && string.Equals(Path.GetFullPath(f.currentFilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    /// <summary>畫面上所有的按鈕（主畫面 + 編輯視窗），欄位的開窗選取也當成「開啟畫面」按鈕</summary>
    internal static List<ButtonDefinition> AllButtons(FormDefinition form) =>
        form.Buttons.Concat(form.Grids.SelectMany(g => g.EditButtons))
            .Concat(form.Grids.Where(g => g.EditPrint != null).Select(g => g.EditPrint))                                   // 編輯視窗工具列「列印」的樣板（發布、匯出時一起帶）
            .Concat(form.Grids.SelectMany(g => g.EditPrintMenu?.Buttons ?? new List<ButtonDefinition>()))                  // 列印選單上各按鈕的樣板
            .Concat(form.ColumnButtons())                                                                                  // Grid 上的自訂按鈕欄位
            .Concat(form.Fields.Select(ButtonRunner.PickerButton))
            .Concat(form.Grids.SelectMany(g => g.Columns.Concat(g.EditLists.SelectMany(l => l.Columns)))
                          .Select(c => ButtonRunner.PickerButton(InputHelper.FromGridColumn(c, false))))
            .Concat(form.Grids.Select(g => ButtonRunner.ListOpenButton(g)))                                                  // 清單的雙擊開啟畫面（含依條件開啟）
            .Concat(form.Grids.SelectMany(g => g.EditLists).Select(l => ButtonRunner.ListOpenButton(l)))
            .Where(b => b != null).ToList();

    /// <summary>發布時的畫面名稱：沒有改過標題（還是預設的「新畫面」或空白）就用檔名（不含副檔名）</summary>
    internal static string PublishTitle(FormDefinition form, string key) =>
        string.IsNullOrWhiteSpace(form.Title) || form.Title == new FormDefinition().Title ? key : form.Title;

    /// <summary>發布一個畫面和它的按鈕用到的列印樣板，回傳畫面的版本</summary>
    internal static int PublishOne(string cs, string key, FormDefinition form, string path, List<string> notes)
    {
        string folder = Path.GetDirectoryName(path);
        string title = PublishTitle(form, key);
        if (title != form.Title)
        {
            form = FormDefinition.FromJson(form.ToJson());     // 複製一份再改標題，不動到設計中的畫面
            form.Title = title;
        }
        int version = SysDb.Publish(cs, key, "form", form.Title, form.ToJson(), SysContext.User.UserId);
        foreach (var b in AllButtons(form).Where(b => b.Action == ButtonAction.列印報表 && !string.IsNullOrWhiteSpace(b.PrintTemplate)))
        {
            string template = ButtonRunner.ResolvePath(b.PrintTemplate, folder);
            if (File.Exists(template)) SysDb.Publish(cs, Path.GetFileName(template), "print", Path.GetFileName(template), File.ReadAllText(template), SysContext.User.UserId);
            else notes.Add($"找不到列印樣板檔：{template}");
        }
        Audit.Write(key, form.TableName, "發布", "FormKey=" + key, $"第 {version} 版");
        return version;
    }

    /// <summary>
    /// 「開啟畫面」按鈕指向的畫面，以及那些畫面再開啟的畫面（不含自己、不重複）；
    /// 本機找不到畫面定義檔的記到 notes
    /// </summary>
    private static List<(string Key, string Path, FormDefinition Def)> RelatedForms(FormDefinition root, string rootPath, List<string> notes)
    {
        var result = new List<(string, string, FormDefinition)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileNameWithoutExtension(rootPath) };
        var queue = new Queue<(FormDefinition Def, string Path)>();
        queue.Enqueue((root, rootPath));
        while (queue.Count > 0)
        {
            var (form, path) = queue.Dequeue();
            string folder = Path.GetDirectoryName(path);
            foreach (var (b, targetForm) in AllButtons(form).Where(b => b.OpensForm).SelectMany(b => b.AllTargetForms.Select(t => (b, t))))
            {
                string key = Path.GetFileNameWithoutExtension(targetForm);
                if (!seen.Add(key)) continue;
                string file = ButtonRunner.ResolvePath(targetForm, folder);
                if (!File.Exists(file)) file = Path.Combine(folder, key + ".json");
                // 系統上只認代號（檔名），本機可能有好幾個同名的檔案（例如子資料夾裡的舊檔）：
                // 有設計視窗正在編輯同代號的畫面就用那個檔；否則跟 Forms 資料夾裡的同名檔比，用比較新的
                var editing = Application.OpenForms.OfType<DesignerForm>().FirstOrDefault(f => !f.IsDisposed && f.currentFilePath != null && File.Exists(f.currentFilePath)
                                                                                         && Path.GetFileNameWithoutExtension(f.currentFilePath).Equals(key, StringComparison.OrdinalIgnoreCase));
                string standard = LocalFileOf(key);
                string chosen = editing?.currentFilePath
                                ?? (File.Exists(standard) && (!File.Exists(file) || File.GetLastWriteTime(standard) > File.GetLastWriteTime(file)) ? standard : file);
                if (File.Exists(file) && !string.Equals(Path.GetFullPath(chosen), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                    notes.Add($"按鈕「{b.Text}」指向 {file}，但 {chosen} 比較新（或正在編輯），一併發布用的是後者；建議把按鈕改指向它、刪掉舊檔");
                file = chosen;
                if (!File.Exists(file))
                {
                    notes.Add($"按鈕「{b.Text}」要開啟的畫面「{key}」在本機找不到畫面定義檔，沒有一併發布");
                    continue;
                }
                try
                {
                    var target = FormDefinition.Load(file);
                    result.Add((key, file, target));
                    queue.Enqueue((target, file));
                }
                catch (Exception ex)
                {
                    notes.Add($"畫面「{key}」讀取失敗，沒有一併發布：{ex.Message}");
                }
            }
        }
        return result;
    }

    /// <summary>開啟已發布的畫面：從系統資料庫讀出來編輯，存檔時寫到預設的 Forms 資料夾（同檔名）</summary>
    private void OpenPublished()
    {
        if (!SysContext.Active) return;
        var list = SysDb.LoadPublished(SysContext.Connection, "form");
        using var dlg = new PickListDialog("開啟已發布的畫面（勾一個）",
            list.Select(p => new PickListDialog.Item(p.FormKey, $"{p.Title ?? p.FormKey}　［{p.FormKey}］第 {p.Version} 版　{p.PublishedBy} {p.PublishedAt:yyyy/MM/dd HH:mm}")));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        LoadPublishedKey(dlg.PickedKeys[0]);
    }

    /// <summary>從系統資料庫讀已發布的畫面來編輯，存檔時寫到預設的 Forms 資料夾（同檔名）</summary>
    private void LoadPublishedKey(string key)
    {
        try
        {
            NewForm();
            def = FormDefinition.FromJson(SysDb.LoadContent(SysContext.Connection, key));
            def.FormKey = key;
            currentFilePath = LocalFileOf(key);
            def.SourcePath = currentFilePath;
            if (!string.IsNullOrWhiteSpace(def.ConnectionString)) SetConnection(def.ConnectionString, def.DatabaseType);
            BuildCanvas();
            ReloadDefTableColumns();
            history.Reset();
            MarkSaved();
            LoadPublishedBaseline();
            UpdateStatus($"已開啟已發布的畫面 {key}（存檔會寫到 {currentFilePath}）");
            AutoConnect($"已開啟已發布的畫面 {key}（存檔會寫到 {currentFilePath}）");
        }
        catch (Exception ex)
        {
            MessageBox.Show("開啟失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>新畫面第一次存檔時預設的資料夾；null = Forms 資料夾（從按鈕「畫面定義檔」開的設計視窗 = 按鈕所在畫面的資料夾）</summary>
    private string saveFolder;

    /// <summary>
    /// 按鈕「畫面定義檔」空白時按「…」：開一個新的畫面設計視窗（沿用目前的資料庫連線，左邊直接列出資料表，可以拖資料表、欄位進來），
    /// 關閉時回傳存好的畫面定義檔完整路徑；沒存檔（或有修改沒存）= null。也可以在這個視窗按「開啟」改選已經有的畫面
    /// </summary>
    public static string DesignNewTarget(IWin32Window owner, string connectionString, string folder)
    {
        // 屬性面板的「…」（公式、清單 SQL）是共用的 static，新視窗會改掉，關閉後還原給原本的視窗
        var fields = FormulaEditor.Fields;
        var details = FormulaEditor.DetailFields;
        var generate = ListSqlEditor.Generate;
        var readColumns = ListSqlEditor.ReadColumns;
        try
        {
            using var designer = new DesignerForm { saveFolder = folder, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent };
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                var kind = DbDialect.Of(connectionString).Kind;
                designer.SetConnection(connectionString, kind);
                designer.def.DatabaseType = kind;
                designer.def.ConnectionString = connectionString;
                designer.MarkSaved();
                designer.Shown += (s, e) => designer.AutoConnect("新畫面");
            }
            designer.ShowDialog(owner);
            string path = designer.currentFilePath;
            return path != null && File.Exists(path) && !designer.HasUnsavedChanges ? path : null;
        }
        finally
        {
            FormulaEditor.Fields = fields;
            FormulaEditor.DetailFields = details;
            ListSqlEditor.Generate = generate;
            ListSqlEditor.ReadColumns = readColumns;
        }
    }

    /// <summary>存檔；回傳 true = 存好了</summary>
    private bool SaveForm(bool saveAs)
    {
        if (def.Fields.Count == 0 && !def.Grids.Any(g => g.IsSqlList || g.IsMasterList))       // 只放 SQL 清單、單頭清單的畫面不需要欄位
        {
            MessageBox.Show("畫面上還沒有欄位（或清單）。", "提醒");
            return false;
        }
        if (saveAs || currentFilePath == null)
        {
            using var dlg = new SaveFileDialog { Filter = "畫面定義 (*.json)|*.json", InitialDirectory = saveFolder ?? EnsureFolder(), FileName = def.Title + ".json" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            currentFilePath = dlg.FileName;
        }
        try
        {
            def.Save(currentFilePath);
            MarkSaved();
            propertyGrid.Refresh();                          // 開窗畫面等路徑存檔時改成相對路徑了
            UpdateStatus("已存檔 " + Path.GetFileName(currentFilePath));
            var problems = AfterChangeProblems();
            if (problems.Count > 0)
                MessageBox.Show(this, "已存檔，但執行後動作有欄位對不上，這幾行執行時算不出來：" + Environment.NewLine + Environment.NewLine
                                + string.Join(Environment.NewLine, problems), "執行後動作", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("存檔失敗：" + ex.Message, "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>
    /// 檢查每個 Grid（畫面上的欄位、Grid 的欄位）和編輯視窗明細清單（編輯視窗的欄位、明細清單的欄位）的「執行後動作」，
    /// 回傳對不上的地方
    /// </summary>
    private List<string> AfterChangeProblems()
    {
        var problems = new List<string>();
        var screen = def.Fields.Select(f => f.Column).ToList();
        var others = screen.Concat(defTableColumns.Select(c => c.Name)).ToList();
        var gridColumns = def.Grids.SelectMany(g => g.Columns).Select(c => c.Column).ToList();
        foreach (var g in def.Grids.Where(g => !string.IsNullOrWhiteSpace(g.AfterChange)))
            problems.AddRange(GridCells.CheckAfterChange(g.AfterChange, screen, gridColumns, others)
                .Select(p => $"Grid「{g.Title ?? g.TableName}」{p}"));
        foreach (var g in def.Grids)
        {
            // 編輯視窗：欄位是 Grid 的欄位、文字標籤；明細清單之間可以互相加總
            var window = g.Columns.Select(c => c.Column).Concat(g.EditTextLabels.Select(t => t.Column)).ToList();
            var listColumns = g.EditLists.SelectMany(l => l.Columns).Select(c => c.Column).ToList();
            foreach (var l in g.EditLists.Where(l => !string.IsNullOrWhiteSpace(l.AfterChange)))
                problems.AddRange(GridCells.CheckAfterChange(l.AfterChange, window, listColumns, window)
                    .Select(p => $"編輯視窗明細清單「{l.Title ?? l.TableName}」{p}"));
        }
        return problems;
    }

    private static string EnsureFolder()
    {
        Directory.CreateDirectory(FormDefinition.DefaultFolder);
        return FormDefinition.DefaultFolder;
    }

    /// <summary>預覽執行；debug = 每個執行的 SQL（參數值、結果、錯誤）都顯示在「SQL 紀錄（Debug）」視窗（從這個預覽開出去的畫面也一樣）</summary>
    private void Preview(bool debug = false)
    {
        if (def.Fields.Count == 0 && !def.Grids.Any(g => g.IsSqlList || g.IsMasterList))       // 只放 SQL 清單、單頭清單的畫面不需要欄位
        {
            MessageBox.Show("畫面上還沒有欄位（或清單）。", "提醒");
            return;
        }
        if (!debug)
        {
            new RuntimeForm(def).Show(this);
            return;
        }
        SqlDebug.Begin();                                  // 建立畫面前就開始，開啟時讀資料的 SQL 也記得到
        try
        {
            var form = new RuntimeForm(def);
            SqlDebug.Attach(form);                         // 關閉時結束 Debug
            form.Show(this);
        }
        catch
        {
            SqlDebug.End();
            throw;
        }
    }
}
