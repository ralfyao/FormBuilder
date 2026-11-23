namespace FormBuilder
{
    partial class GridColumnsDialog
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();
            this.columnGroup = new System.Windows.Forms.GroupBox();
            this.dgvColumns = new System.Windows.Forms.DataGridView();
            this.colVisible = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            this.colColumn = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colType = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colHeader = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colWidth = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colIsKey = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            this.colNoEntry = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            this.colSource = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colCellType = new System.Windows.Forms.DataGridViewComboBoxColumn();
            this.colCellOptions = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colFormula = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colDecimals = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.colThousands = new System.Windows.Forms.DataGridViewCheckBoxColumn();
            this.colAfterSelect = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.ctxJoin = new System.Windows.Forms.ContextMenuStrip(this.components);
            this.miRemoveJoin = new System.Windows.Forms.ToolStripMenuItem();
            this.linkGroup = new System.Windows.Forms.GroupBox();
            this.dgvLinks = new System.Windows.Forms.DataGridView();
            this.colMaster = new System.Windows.Forms.DataGridViewComboBoxColumn();
            this.colDetail = new System.Windows.Forms.DataGridViewComboBoxColumn();
            this.bottom = new System.Windows.Forms.Panel();
            this.btnLayout = new System.Windows.Forms.Button();
            this.btnJoin = new System.Windows.Forms.Button();
            this.btnCustom = new System.Windows.Forms.Button();
            this.btnUp = new System.Windows.Forms.Button();
            this.btnDown = new System.Windows.Forms.Button();
            this.btnNone = new System.Windows.Forms.Button();
            this.btnAll = new System.Windows.Forms.Button();
            this.btnOk = new System.Windows.Forms.Button();
            this.btnCancel = new System.Windows.Forms.Button();
            this.columnGroup.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvColumns)).BeginInit();
            this.linkGroup.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.dgvLinks)).BeginInit();
            this.bottom.SuspendLayout();
            this.SuspendLayout();
            //
            // columnGroup
            //
            this.columnGroup.Controls.Add(this.dgvColumns);
            this.columnGroup.Dock = System.Windows.Forms.DockStyle.Fill;
            this.columnGroup.Location = new System.Drawing.Point(0, 150);
            this.columnGroup.Name = "columnGroup";
            this.columnGroup.Padding = new System.Windows.Forms.Padding(6);
            this.columnGroup.Size = new System.Drawing.Size(744, 413);
            this.columnGroup.TabIndex = 0;
            this.columnGroup.TabStop = false;
            this.columnGroup.Text = "Grid 欄位（勾選要顯示的欄位；主鍵用來修改、刪除明細）";
            //
            // dgvColumns
            //
            this.dgvColumns.AllowUserToAddRows = false;
            this.dgvColumns.AllowUserToDeleteRows = false;
            this.dgvColumns.AutoGenerateColumns = false;
            this.dgvColumns.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.colVisible,
            this.colColumn,
            this.colType,
            this.colHeader,
            this.colWidth,
            this.colIsKey,
            this.colNoEntry,
            this.colCellType,
            this.colCellOptions,
            this.colFormula,
            this.colDecimals,
            this.colThousands,
            this.colAfterSelect,
            this.colSource});
            this.dgvColumns.Dock = System.Windows.Forms.DockStyle.Fill;
            this.dgvColumns.Name = "dgvColumns";
            this.dgvColumns.RowHeadersVisible = false;
            this.dgvColumns.TabIndex = 0;
            //
            // colVisible
            //
            this.colVisible.DataPropertyName = "Visible";
            this.colVisible.HeaderText = "顯示";
            this.colVisible.Name = "colVisible";
            this.colVisible.Width = 50;
            //
            // colColumn
            //
            this.colColumn.DataPropertyName = "Column";
            this.colColumn.HeaderText = "欄位";
            this.colColumn.Name = "colColumn";
            this.colColumn.ReadOnly = true;
            this.colColumn.Width = 140;
            //
            // colType
            //
            this.colType.DataPropertyName = "Type";
            this.colType.HeaderText = "型別";
            this.colType.Name = "colType";
            this.colType.ReadOnly = true;
            this.colType.Width = 110;
            //
            // colHeader
            //
            this.colHeader.DataPropertyName = "Header";
            this.colHeader.HeaderText = "標題";
            this.colHeader.Name = "colHeader";
            this.colHeader.Width = 180;
            //
            // colWidth
            //
            this.colWidth.DataPropertyName = "Width";
            this.colWidth.HeaderText = "寬度";
            this.colWidth.Name = "colWidth";
            this.colWidth.Width = 60;
            //
            // colIsKey
            //
            this.colIsKey.DataPropertyName = "IsKey";
            this.colIsKey.HeaderText = "主鍵";
            this.colIsKey.Name = "colIsKey";
            this.colIsKey.Width = 50;
            //
            // colNoEntry
            //
            this.colNoEntry.DataPropertyName = "NoEntry";
            this.colNoEntry.HeaderText = "只顯示";
            this.colNoEntry.Name = "colNoEntry";
            this.colNoEntry.Width = 60;
            //
            // colCellType
            //
            this.colCellType.DataPropertyName = "CellType";
            this.colCellType.DisplayStyle = System.Windows.Forms.DataGridViewComboBoxDisplayStyle.ComboBox;
            this.colCellType.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
            this.colCellType.HeaderText = "輸入方式";
            this.colCellType.Items.AddRange(new object[] {
            "自動",
            "文字框",
            "下拉選單",
            "勾選框",
            "日期選擇",
            "按鈕",
            "開窗選取",
            "多欄下拉選單",
            "時間選擇"});
            this.colCellType.Name = "colCellType";
            this.colCellType.ToolTipText = "Grid 儲存格的輸入方式；自動 = bit 用勾選框、日期用日期選擇，其他用文字框";
            this.colCellType.Width = 90;
            //
            // colCellOptions
            //
            this.colCellOptions.DataPropertyName = "CellOptions";
            this.colCellOptions.HeaderText = "選項 / 格式";
            this.colCellOptions.Name = "colCellOptions";
            this.colCellOptions.ToolTipText = "下拉選單：A=甲類,B=乙類 或 SELECT 值, 顯示 FROM …；多欄下拉選單：SELECT 值, 其他欄位… FROM …（拉下來用表格列出每個欄位）；勾選框：勾選值/取消值，例如 Y/N；日期選擇：文字欄位的日期格式，例如 yyyyMMdd；時間選擇：文字欄位的時間格式，例如 HHmm（預設 HH:mm）";
            this.colCellOptions.Width = 200;
            //
            // colFormula
            //
            this.colFormula.DataPropertyName = "Formula";
            this.colFormula.HeaderText = "公式";
            this.colFormula.Name = "colFormula";
            this.colFormula.ToolTipText = "用同一列的欄位名稱和數字做 + - * /，例如：數量 * 單價。雙擊開啟公式編輯視窗；有公式的欄位不能輸入，用到的欄位改了就重算";
            this.colFormula.Width = 180;
            //
            // colDecimals
            //
            this.colDecimals.DataPropertyName = "Decimals";
            this.colDecimals.HeaderText = "小數";
            this.colDecimals.Name = "colDecimals";
            this.colDecimals.ToolTipText = "公式結果的小數位數（四捨五入）；空白 = 自動（最多 4 位）。整數欄位一律取到整數";
            this.colDecimals.Width = 50;
            //
            // colThousands
            //
            this.colThousands.DataPropertyName = "Thousands";
            this.colThousands.HeaderText = "千分位";
            this.colThousands.Name = "colThousands";
            this.colThousands.ToolTipText = "數字欄位在 Grid 上顯示千分號（例如 60,030）。金額類（decimal、money…）預設勾，整數預設不勾";
            this.colThousands.Width = 55;
            //
            // colAfterSelect
            //
            this.colAfterSelect.DataPropertyName = "AfterSelect";
            this.colAfterSelect.HeaderText = "執行後動作";
            this.colAfterSelect.Name = "colAfterSelect";
            this.colAfterSelect.ReadOnly = true;
            this.colAfterSelect.ToolTipText = "雙擊設定：這一格的值改了就執行 SQL，查出來的值帶進同一列的其他欄位（例如選了產品編號，帶出品名規格、單位、單價）";
            this.colAfterSelect.Width = 200;
            //
            // colSource
            //
            this.colSource.DataPropertyName = "Source";
            this.colSource.HeaderText = "來源（JOIN）";
            this.colSource.Name = "colSource";
            this.colSource.ReadOnly = true;
            this.colSource.Width = 200;
            //
            // ctxJoin
            //
            this.ctxJoin.Items.AddRange(new System.Windows.Forms.ToolStripItem[] {
            this.miRemoveJoin});
            this.ctxJoin.Name = "ctxJoin";
            //
            // miRemoveJoin
            //
            this.miRemoveJoin.Name = "miRemoveJoin";
            this.miRemoveJoin.Text = "移除這個 JOIN（連同它帶進來的欄位）";
            //
            // linkGroup
            //
            this.linkGroup.Controls.Add(this.dgvLinks);
            this.linkGroup.Dock = System.Windows.Forms.DockStyle.Top;
            this.linkGroup.Location = new System.Drawing.Point(0, 0);
            this.linkGroup.Name = "linkGroup";
            this.linkGroup.Padding = new System.Windows.Forms.Padding(6);
            this.linkGroup.Size = new System.Drawing.Size(744, 150);
            this.linkGroup.TabIndex = 1;
            this.linkGroup.TabStop = false;
            this.linkGroup.Text = "關聯欄位（單身只列出「單身欄位 = 目前單頭欄位值」的資料；新增明細時自動帶入）";
            //
            // dgvLinks
            //
            this.dgvLinks.AutoGenerateColumns = false;
            this.dgvLinks.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.colMaster,
            this.colDetail});
            this.dgvLinks.Dock = System.Windows.Forms.DockStyle.Fill;
            this.dgvLinks.Name = "dgvLinks";
            this.dgvLinks.RowHeadersWidth = 24;
            this.dgvLinks.TabIndex = 0;
            //
            // colMaster
            //
            this.colMaster.DataPropertyName = "Master";
            this.colMaster.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
            this.colMaster.HeaderText = "單頭欄位";
            this.colMaster.Name = "colMaster";
            this.colMaster.Width = 250;
            //
            // colDetail
            //
            this.colDetail.DataPropertyName = "Detail";
            this.colDetail.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
            this.colDetail.HeaderText = "單身欄位";
            this.colDetail.Name = "colDetail";
            this.colDetail.Width = 250;
            //
            // bottom
            //
            this.bottom.Controls.Add(this.btnLayout);
            this.bottom.Controls.Add(this.btnCustom);
            this.bottom.Controls.Add(this.btnJoin);
            this.bottom.Controls.Add(this.btnDown);
            this.bottom.Controls.Add(this.btnUp);
            this.bottom.Controls.Add(this.btnNone);
            this.bottom.Controls.Add(this.btnAll);
            this.bottom.Controls.Add(this.btnOk);
            this.bottom.Controls.Add(this.btnCancel);
            this.bottom.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.bottom.Location = new System.Drawing.Point(0, 563);
            this.bottom.Name = "bottom";
            this.bottom.Padding = new System.Windows.Forms.Padding(6);
            this.bottom.Size = new System.Drawing.Size(744, 38);
            this.bottom.TabIndex = 2;
            //
            // btnLayout
            //
            this.btnLayout.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnLayout.Name = "btnLayout";
            this.btnLayout.Size = new System.Drawing.Size(120, 26);
            this.btnLayout.TabIndex = 0;
            this.btnLayout.Text = "編輯視窗版面…";
            //
            // btnJoin
            //
            this.btnJoin.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnJoin.Name = "btnJoin";
            this.btnJoin.Size = new System.Drawing.Size(140, 26);
            this.btnJoin.TabIndex = 5;
            this.btnJoin.Text = "JOIN 其他資料表…";
            //
            // btnCustom
            //
            this.btnCustom.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnCustom.Name = "btnCustom";
            this.btnCustom.Size = new System.Drawing.Size(120, 26);
            this.btnCustom.TabIndex = 8;
            this.btnCustom.Text = "新增自訂欄位…";
            //
            // btnUp
            //
            this.btnUp.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnUp.Name = "btnUp";
            this.btnUp.Size = new System.Drawing.Size(70, 26);
            this.btnUp.TabIndex = 6;
            this.btnUp.Text = "▲ 上移";
            //
            // btnDown
            //
            this.btnDown.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnDown.Name = "btnDown";
            this.btnDown.Size = new System.Drawing.Size(70, 26);
            this.btnDown.TabIndex = 7;
            this.btnDown.Text = "▼ 下移";
            //
            // btnNone
            //
            this.btnNone.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnNone.Name = "btnNone";
            this.btnNone.Size = new System.Drawing.Size(70, 26);
            this.btnNone.TabIndex = 1;
            this.btnNone.Text = "全不選";
            //
            // btnAll
            //
            this.btnAll.Dock = System.Windows.Forms.DockStyle.Left;
            this.btnAll.Name = "btnAll";
            this.btnAll.Size = new System.Drawing.Size(70, 26);
            this.btnAll.TabIndex = 2;
            this.btnAll.Text = "全選";
            //
            // btnOk
            //
            this.btnOk.Dock = System.Windows.Forms.DockStyle.Right;
            this.btnOk.Name = "btnOk";
            this.btnOk.Size = new System.Drawing.Size(90, 26);
            this.btnOk.TabIndex = 3;
            this.btnOk.Text = "確定";
            //
            // btnCancel
            //
            this.btnCancel.DialogResult = System.Windows.Forms.DialogResult.Cancel;
            this.btnCancel.Dock = System.Windows.Forms.DockStyle.Right;
            this.btnCancel.Name = "btnCancel";
            this.btnCancel.Size = new System.Drawing.Size(90, 26);
            this.btnCancel.TabIndex = 4;
            this.btnCancel.Text = "取消";
            //
            // GridColumnsDialog
            //
            this.CancelButton = this.btnCancel;
            this.ClientSize = new System.Drawing.Size(880, 601);
            this.Controls.Add(this.columnGroup);
            this.Controls.Add(this.linkGroup);
            this.Controls.Add(this.bottom);
            this.Font = new System.Drawing.Font("Microsoft JhengHei UI", 9F);
            this.MinimizeBox = false;
            this.Name = "GridColumnsDialog";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            this.Text = "單身欄位設定";
            this.columnGroup.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.dgvColumns)).EndInit();
            this.linkGroup.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.dgvLinks)).EndInit();
            this.bottom.ResumeLayout(false);
            this.ResumeLayout(false);
            this.columnGroup.PerformLayout();
            this.linkGroup.PerformLayout();
            this.bottom.PerformLayout();
            this.PerformLayout();
        }

        #endregion

        private System.Windows.Forms.GroupBox columnGroup;
        private System.Windows.Forms.DataGridView dgvColumns;
        private System.Windows.Forms.DataGridViewCheckBoxColumn colVisible;
        private System.Windows.Forms.DataGridViewTextBoxColumn colColumn;
        private System.Windows.Forms.DataGridViewTextBoxColumn colType;
        private System.Windows.Forms.DataGridViewTextBoxColumn colHeader;
        private System.Windows.Forms.DataGridViewTextBoxColumn colWidth;
        private System.Windows.Forms.DataGridViewCheckBoxColumn colIsKey;
        private System.Windows.Forms.DataGridViewCheckBoxColumn colNoEntry;
        private System.Windows.Forms.GroupBox linkGroup;
        private System.Windows.Forms.DataGridView dgvLinks;
        private System.Windows.Forms.DataGridViewComboBoxColumn colMaster;
        private System.Windows.Forms.DataGridViewComboBoxColumn colDetail;
        private System.Windows.Forms.Panel bottom;
        private System.Windows.Forms.DataGridViewTextBoxColumn colSource;
        private System.Windows.Forms.DataGridViewComboBoxColumn colCellType;
        private System.Windows.Forms.DataGridViewTextBoxColumn colCellOptions;
        private System.Windows.Forms.DataGridViewTextBoxColumn colFormula;
        private System.Windows.Forms.DataGridViewTextBoxColumn colDecimals;
        private System.Windows.Forms.DataGridViewCheckBoxColumn colThousands;
        private System.Windows.Forms.DataGridViewTextBoxColumn colAfterSelect;
        private System.Windows.Forms.ContextMenuStrip ctxJoin;
        private System.Windows.Forms.ToolStripMenuItem miRemoveJoin;
        private System.Windows.Forms.Button btnJoin;
        private System.Windows.Forms.Button btnCustom;
        private System.Windows.Forms.Button btnUp;
        private System.Windows.Forms.Button btnDown;
        private System.Windows.Forms.Button btnLayout;
        private System.Windows.Forms.Button btnNone;
        private System.Windows.Forms.Button btnAll;
        private System.Windows.Forms.Button btnOk;
        private System.Windows.Forms.Button btnCancel;
    }
}
