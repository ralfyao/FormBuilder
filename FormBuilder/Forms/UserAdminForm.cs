using System.Data;

namespace FormBuilder;

/// <summary>
/// 使用者、角色與權限（管理者用）：
/// 「使用者」頁籤新增帳號、重設密碼（同時解鎖）、改姓名 / 管理者 / 啟用，右邊勾選所屬角色；
/// 「角色與權限」頁籤管理角色，勾選每個角色對各個已發布畫面的開啟、編修（新增 / 修改 / 刪除）、核准、報表、輸出權限
/// </summary>
public partial class UserAdminForm : Form
{
    private static string Cs => SysContext.Connection;
    private DataTable users;
    private readonly DataTable perms = new();
    private bool loadingRoles;
    private bool syncing;

    /// <summary>權限勾選欄：資料欄名稱、顯示名稱（編修 = 新增、修改、刪除；報表 = 列印）</summary>
    private static readonly (string Name, string Header, string Tip)[] PermFlags =
    {
        ("Open", "開啟", "可以在選單看到並開啟這個畫面"),
        ("Modify", "編修", "新增、修改、刪除資料（含批次刪除）、單身明細、執行SQL 按鈕"),
        ("Approve", "核准", "生效 / 取消生效（含批次）；系統管理者不受限"),
        ("Print", "報表", "列印、列印報表"),
        ("Export", "輸出", "清單匯出 Excel / CSV"),
    };

    private sealed record RoleItem(string Id, string Name)
    {
        public override string ToString() => $"{Name}（{Id}）";
    }

    public UserAdminForm()
    {
        InitializeComponent();
        // ---- 使用者 ----
        dgvUsers.SelectionChanged += (s, e) => ShowUserRoles();
        clbRoles.ItemCheck += (s, e) => { if (!loadingRoles) BeginInvoke(SaveUserRoles); };     // 勾選狀態變更後才存
        btnNewUser.Click += (s, e) => NewUser();
        btnResetPwd.Click += (s, e) => ResetPassword();
        btnSaveUsers.Click += (s, e) => SaveUsers();

        // ---- 角色與權限 ----
        perms.Columns.Add("FormKey", typeof(string));
        perms.Columns.Add("Title", typeof(string));
        perms.Columns.Add("Display", typeof(string));            // 選單上的名稱，依層級縮排；資料夾前面加 📁
        perms.Columns.Add("IsFolder", typeof(bool));             // 選單資料夾：勾選 = 底下的畫面全部勾選，不存檔
        perms.Columns.Add("Depth", typeof(int));
        foreach (var f in PermFlags) perms.Columns.Add(f.Name, typeof(bool));
        perms.Columns.Add("Note", typeof(string));
        perms.Columns.Add("ValidUntil", typeof(DateTime));
        SetupPermColumns();
        dgvPerms.DataSource = perms;
        dgvPerms.DataError += (s, e) => e.ThrowException = false;
        // 職務代理效期：選日期；按 Delete 清掉（= 不限）
        dgvPerms.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Delete && dgvPerms.CurrentCell?.OwningColumn.DataPropertyName is "ValidUntil" or "Note"
                && dgvPerms.CurrentRow?.DataBoundItem is DataRowView v && v["IsFolder"] is not true)
            {
                v[dgvPerms.CurrentCell.OwningColumn.DataPropertyName] = DBNull.Value;
                e.Handled = true;
            }
        };
        // 資料夾列只有勾選框能動（註記、職務代理效期屬於畫面）
        dgvPerms.CellBeginEdit += (s, e) =>
        {
            if (e.RowIndex >= 0 && dgvPerms.Columns[e.ColumnIndex].DataPropertyName is "Note" or "ValidUntil"
                && dgvPerms.Rows[e.RowIndex].DataBoundItem is DataRowView { Row: var row } && row["IsFolder"] is true)
                e.Cancel = true;
        };
        // 資料夾列：粗體、灰底
        var folderFont = new Font(dgvPerms.Font, FontStyle.Bold);
        Disposed += (s, e) => folderFont.Dispose();
        dgvPerms.CellFormatting += (s, e) =>
        {
            if (e.RowIndex < 0 || dgvPerms.Rows[e.RowIndex].DataBoundItem is not DataRowView { Row: var row } || row["IsFolder"] is not true) return;
            e.CellStyle.BackColor = Color.FromArgb(235, 240, 248);
            e.CellStyle.Font = folderFont;
        };
        lstRoles.SelectedIndexChanged += (s, e) => LoadPerms();
        btnNewRole.Click += (s, e) => NewRole();
        btnRenameRole.Click += (s, e) => RenameRole();
        btnDeleteRole.Click += (s, e) => DeleteRole();
        btnAllPerms.Click += (s, e) => SetAllPerms(true);
        btnNoPerms.Click += (s, e) => SetAllPerms(false);
        btnSavePerms.Click += (s, e) => SavePerms();
        // 勾選資料夾 = 底下的畫面全部跟著勾；同一個畫面在選單出現兩次時兩列一起變；
        // 勾「編修 / 核准 / 報表 / 輸出」時自動勾「開啟」（沒有開啟權限其他都用不到）
        dgvPerms.CellValueChanged += (s, e) =>
        {
            if (syncing || e.RowIndex < 0) return;
            string flag = dgvPerms.Columns[e.ColumnIndex].DataPropertyName;
            if (!PermFlags.Any(f => f.Name == flag) || dgvPerms.Rows[e.RowIndex].DataBoundItem is not DataRowView v) return;
            syncing = true;
            try
            {
                bool on = v[flag] is true;
                var targets = v["IsFolder"] is true ? FormsUnder(v.Row)
                            : perms.Rows.Cast<DataRow>().Where(r => r["IsFolder"] is not true && string.Equals((string)r["FormKey"], (string)v["FormKey"], StringComparison.OrdinalIgnoreCase));
                foreach (var r in targets.ToList())
                {
                    r[flag] = on;
                    if (on && flag != "Open") r["Open"] = true;
                }
                RefreshFolders();
            }
            finally
            {
                syncing = false;
            }
        };
        dgvPerms.CurrentCellDirtyStateChanged += (s, e) => { if (dgvPerms.IsCurrentCellDirty) dgvPerms.CommitEdit(DataGridViewDataErrorContexts.Commit); };

        LoadUsers();
        LoadRoles();
    }

    // ================= 使用者 =================

    private void LoadUsers()
    {
        users = SysDb.LoadUsers(Cs);
        dgvUsers.DataSource = users;
        var headers = new Dictionary<string, string>
        {
            ["UserId"] = "帳號", ["UserName"] = "姓名", ["IsAdmin"] = "管理者", ["IsActive"] = "啟用", ["IsLocked"] = "已鎖定", ["LastLogin"] = "最後登入",
        };
        foreach (DataGridViewColumn col in dgvUsers.Columns)
        {
            col.HeaderText = headers.GetValueOrDefault(col.DataPropertyName, col.HeaderText);
            col.ReadOnly = col.DataPropertyName is "UserId" or "IsLocked" or "LastLogin";
        }
        if (dgvUsers.Columns["LastLogin"] is { } last) last.DefaultCellStyle.Format = "yyyy/MM/dd HH:mm";
    }

    private string SelectedUser => dgvUsers.CurrentRow?.DataBoundItem is DataRowView v ? (string)v["UserId"] : null;

    private void ShowUserRoles()
    {
        loadingRoles = true;
        try
        {
            string userId = SelectedUser;
            var mine = userId == null ? new List<string>() : SysDb.LoadUserRoles(Cs, userId);
            for (int i = 0; i < clbRoles.Items.Count; i++)
                clbRoles.SetItemChecked(i, clbRoles.Items[i] is RoleItem r && mine.Contains(r.Id, StringComparer.OrdinalIgnoreCase));
            clbRoles.Enabled = userId != null;
        }
        finally
        {
            loadingRoles = false;
        }
    }

    private void SaveUserRoles()
    {
        string userId = SelectedUser;
        if (userId == null) return;
        var roles = clbRoles.CheckedItems.OfType<RoleItem>().Select(r => r.Id).ToList();
        SysDb.SaveUserRoles(Cs, userId, roles);
        Audit.Write(null, "SYS_UserRole", "權限", "UserId=" + userId, "角色：" + string.Join("、", roles));
    }

    private void NewUser()
    {
        var v = PromptDialog.Ask(this, "新增使用者", values =>
        {
            if (values[0] == "" || values[1] == "") return "請輸入帳號與姓名。";
            if (users.Rows.Cast<DataRow>().Any(r => string.Equals((string)r["UserId"], values[0], StringComparison.OrdinalIgnoreCase))) return "這個帳號已經有了。";
            return PasswordHasher.CheckStrength(values[2]);
        },
            new PromptDialog.Field("帳號"), new PromptDialog.Field("姓名"), new PromptDialog.Field("初始密碼", Password: true));
        if (v == null) return;
        SysDb.CreateUser(Cs, v[0], v[1], v[2], isAdmin: false, mustChange: true);
        Audit.Write(null, "SYS_User", "新增帳號", "UserId=" + v[0], "姓名：" + v[1]);
        LoadUsers();
        MessageBox.Show($"已新增「{v[1]}」。第一次登入時會要求改密碼；記得在右邊勾選角色。", Text);
    }

    private void ResetPassword()
    {
        string userId = SelectedUser;
        if (userId == null) return;
        var v = PromptDialog.Ask(this, $"重設「{userId}」的密碼", values => PasswordHasher.CheckStrength(values[0]),
                                 new PromptDialog.Field("新密碼", Password: true));
        if (v == null) return;
        SysDb.SetPassword(Cs, userId, v[0], mustChange: true);
        Audit.Write(null, "SYS_User", "重設密碼", "UserId=" + userId, "同時解除鎖定");
        LoadUsers();
        MessageBox.Show("已重設密碼並解除鎖定，使用者下次登入時要改密碼。", Text);
    }

    private void SaveUsers()
    {
        dgvUsers.EndEdit();
        int count = 0;
        foreach (DataRow r in users.Rows)
        {
            if (r.RowState != DataRowState.Modified) continue;
            string userId = (string)r["UserId"];
            // 不能把自己的管理者或啟用拿掉（避免沒有人能管理系統）
            if (userId.Equals(SysContext.User.UserId, StringComparison.OrdinalIgnoreCase) && (!(bool)r["IsAdmin"] || !(bool)r["IsActive"]))
            {
                MessageBox.Show("不能取消自己的管理者或啟用。", Text);
                return;
            }
            SysDb.UpdateUser(Cs, userId, Convert.ToString(r["UserName"]).Trim(), (bool)r["IsAdmin"], (bool)r["IsActive"]);
            Audit.Write(null, "SYS_User", "修改帳號", "UserId=" + userId, $"姓名={r["UserName"]}, 管理者={r["IsAdmin"]}, 啟用={r["IsActive"]}");
            count++;
        }
        LoadUsers();
        MessageBox.Show(count == 0 ? "沒有修改。" : $"已儲存 {count} 個使用者。", Text);
    }

    // ================= 角色與權限 =================

    private void LoadRoles(string select = null)
    {
        var roles = SysDb.LoadRoles(Cs).Select(r => new RoleItem(r.RoleId, r.RoleName)).ToList();
        lstRoles.Items.Clear();
        lstRoles.Items.AddRange(roles.ToArray());
        clbRoles.Items.Clear();
        clbRoles.Items.AddRange(roles.ToArray());
        ShowUserRoles();
        int index = roles.FindIndex(r => r.Id == select);
        if (lstRoles.Items.Count > 0) lstRoles.SelectedIndex = Math.Max(0, index);
        else LoadPerms();
    }

    private RoleItem SelectedRole => lstRoles.SelectedItem as RoleItem;

    private void LoadPerms()
    {
        perms.Rows.Clear();
        var role = SelectedRole;
        dgvPerms.Enabled = btnSavePerms.Enabled = btnAllPerms.Enabled = btnNoPerms.Enabled = role != null;
        if (role == null) return;
        var current = SysDb.LoadRolePermissions(Cs, role.Id);
        var published = SysDb.LoadPublished(Cs, "form");
        var titles = published.GroupBy(p => p.FormKey, StringComparer.OrdinalIgnoreCase)
                              .ToDictionary(g => g.Key, g => g.First().Title ?? g.Key, StringComparer.OrdinalIgnoreCase);
        var menu = SysDb.LoadMenu(Cs);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddFolder(string title, int depth) =>
            perms.Rows.Add(DBNull.Value, title, new string('　', depth * 2) + "📁 " + title, true, depth, false, false, false, false, false, DBNull.Value, DBNull.Value);
        void AddForm(string formKey, string title, int depth)
        {
            var rp = current.GetValueOrDefault(formKey) ?? new RolePermission(FormPermission.None, null, null);
            var p = rp.Permission;
            perms.Rows.Add(formKey, title, new string('　', depth * 2) + title, false, depth, p.Open, p.Modify, p.Approve, p.Print, p.Export,
                           (object)rp.Note ?? DBNull.Value, rp.ValidUntil.HasValue ? rp.ValidUntil.Value : DBNull.Value);
        }
        // 依選單的樹狀順序：資料夾一列，底下的畫面縮排；沒有畫面的資料夾不列
        void AddMenu(int? parentId, int depth)
        {
            foreach (var n in menu.Where(n => n.ParentId == parentId))
            {
                if (!n.IsFolder)
                {
                    listed.Add(n.FormKey);
                    AddForm(n.FormKey, n.Title, depth);
                    continue;
                }
                int before = perms.Rows.Count;
                AddFolder(n.Title, depth);
                AddMenu(n.Id, depth + 1);
                if (perms.Rows.Count == before + 1) perms.Rows.RemoveAt(before);
            }
        }
        AddMenu(null, 0);
        // 沒放進選單、但會從其他畫面開啟的（開窗選取、編輯視窗…）一樣要設權限，列在最後面
        var others = titles.Where(t => !listed.Contains(t.Key)).OrderBy(t => t.Key, StringComparer.CurrentCulture).ToList();
        if (others.Count > 0)
        {
            AddFolder("（未放進選單的畫面：開窗選取、編輯視窗等）", 0);
            foreach (var (formKey, title) in others) AddForm(formKey, title, 1);
        }
        RefreshFolders();
        perms.AcceptChanges();
        lblPermHint.Text = $"角色「{role.Name}」對選單上每個畫面的權限（勾資料夾 = 底下的畫面全部勾；使用者有多個角色時取聯集）";
    }

    /// <summary>資料夾列底下（到下一個同層或上層的列為止）的畫面列</summary>
    private IEnumerable<DataRow> FormsUnder(DataRow folder)
    {
        int index = perms.Rows.IndexOf(folder), depth = (int)folder["Depth"];
        for (int i = index + 1; i < perms.Rows.Count && (int)perms.Rows[i]["Depth"] > depth; i++)
            if (perms.Rows[i]["IsFolder"] is not true) yield return perms.Rows[i];
    }

    /// <summary>資料夾的勾選 = 底下的畫面全部都有勾</summary>
    private void RefreshFolders()
    {
        foreach (var folder in perms.Rows.Cast<DataRow>().Where(r => r["IsFolder"] is true).ToList())
        {
            var forms = FormsUnder(folder).ToList();
            foreach (var f in PermFlags)
            {
                bool all = forms.Count > 0 && forms.All(r => r[f.Name] is true);
                if (folder[f.Name] is not bool b || b != all) folder[f.Name] = all;
            }
        }
    }

    /// <summary>權限表的欄位：選單（畫面名稱，依層級縮排）、畫面代號、五個權限勾選、註記、職務代理效期（日期選擇）；不能排序（保持選單順序）</summary>
    private void SetupPermColumns()
    {
        dgvPerms.AutoGenerateColumns = false;
        dgvPerms.Columns.Clear();
        dgvPerms.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Display", HeaderText = "選單 / 畫面名稱", Width = 240, ReadOnly = true, Frozen = true });
        dgvPerms.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "FormKey", HeaderText = "畫面代號", Width = 150, ReadOnly = true, Frozen = true,
                                                             DefaultCellStyle = { ForeColor = SystemColors.GrayText } });
        foreach (var (name, header, tip) in PermFlags)
            dgvPerms.Columns.Add(new DataGridViewCheckBoxColumn { DataPropertyName = name, HeaderText = header, Width = 48, ToolTipText = tip });
        dgvPerms.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName = "Note", HeaderText = "註記", Width = 200, MaxInputLength = 150 });
        dgvPerms.Columns.Add(new CalendarColumn { DataPropertyName = "ValidUntil", HeaderText = "職務代理效期", Width = 110,
                                                  ToolTipText = "過了這天這組權限就失效（例如職務代理到期）；空白 = 不限，按 Delete 清除" });
        foreach (DataGridViewColumn col in dgvPerms.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        GridCells.ApplyGridLines(dgvPerms);
    }

    private void SetAllPerms(bool value)
    {
        foreach (DataRow r in perms.Rows)
            foreach (var f in PermFlags) r[f.Name] = value;
    }

    private void SavePerms()
    {
        var role = SelectedRole;
        if (role == null) return;
        dgvPerms.EndEdit();
        // 資料夾列不存；同一個畫面在選單出現兩次時只存一份
        var map = perms.Rows.Cast<DataRow>().Where(r => r["IsFolder"] is not true)
                       .GroupBy(r => (string)r["FormKey"], StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                       .ToDictionary(r => (string)r["FormKey"],
            // 新增、刪除跟著「編修」（資料庫的新增、刪除欄位存一樣的值）
            r => new RolePermission(new FormPermission((bool)r["Open"], (bool)r["Modify"], (bool)r["Modify"], (bool)r["Modify"], (bool)r["Print"],
                                                       (bool)r["Approve"], (bool)r["Export"]),
                                    r["Note"] as string, r["ValidUntil"] as DateTime?));
        SysDb.SaveRolePermissions(Cs, role.Id, map);
        Audit.Write(null, "SYS_Permission", "權限", "RoleId=" + role.Id,
                    map.Where(p => p.Value.Permission.Any).ToDictionary(p => p.Key, p => DescribePermission(p.Value)));
        perms.AcceptChanges();
        MessageBox.Show($"角色「{role.Name}」的權限已儲存（使用者重新整理選單或重新登入後生效）。", Text);
    }

    /// <summary>稽核紀錄用：「開啟、新增、核准（到 2026/12/31）」</summary>
    private static string DescribePermission(RolePermission rp)
    {
        var p = rp.Permission;
        var names = new (bool On, string Name)[] { (p.Open, "開啟"), (p.Modify, "編修"), (p.Approve, "核准"), (p.Print, "報表"), (p.Export, "輸出") }
            .Where(x => x.On).Select(x => x.Name);
        return string.Join("、", names) + (rp.ValidUntil.HasValue ? $"（到 {rp.ValidUntil:yyyy/MM/dd}）" : "");
    }

    private void NewRole()
    {
        var v = PromptDialog.Ask(this, "新增角色", values =>
            values[0] == "" || values[1] == "" ? "請輸入角色代號與名稱。"
            : lstRoles.Items.OfType<RoleItem>().Any(r => r.Id.Equals(values[0], StringComparison.OrdinalIgnoreCase)) ? "這個角色代號已經有了。" : null,
            new PromptDialog.Field("角色代號"), new PromptDialog.Field("角色名稱"));
        if (v == null) return;
        SysDb.SaveRole(Cs, v[0], v[1]);
        Audit.Write(null, "SYS_Role", "新增角色", "RoleId=" + v[0], v[1]);
        LoadRoles(v[0]);
    }

    private void RenameRole()
    {
        var role = SelectedRole;
        if (role == null) return;
        var v = PromptDialog.Ask(this, "角色改名", values => values[0] == "" ? "請輸入角色名稱。" : null, new PromptDialog.Field("角色名稱", role.Name));
        if (v == null) return;
        SysDb.SaveRole(Cs, role.Id, v[0]);
        LoadRoles(role.Id);
    }

    private void DeleteRole()
    {
        var role = SelectedRole;
        if (role == null) return;
        if (MessageBox.Show($"確定要刪除角色「{role.Name}」嗎？屬於這個角色的使用者會失去它的權限。", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        SysDb.DeleteRole(Cs, role.Id);
        Audit.Write(null, "SYS_Role", "刪除角色", "RoleId=" + role.Id, role.Name);
        LoadRoles();
    }
}
