using System.Globalization;

namespace FormBuilder;

/// <summary>選項按鈕群組：每個選項一個 RadioButton，一次只能選一個；值是選項的「值」</summary>
public class RadioGroup : FlowLayoutPanel
{
    private readonly List<(RadioButton Button, string Value)> options = new();

    public RadioGroup(IEnumerable<ComboItem> items)
    {
        AutoScroll = true;
        WrapContents = true;
        BackColor = Color.Transparent;
        foreach (var item in items)
        {
            var radio = new RadioButton { Text = item.Text, AutoSize = true, Margin = new Padding(0, 3, 14, 3) };
            radio.CheckedChanged += (s, e) => { if (radio.Checked || SelectedValue == null) SelectedValueChanged?.Invoke(this, EventArgs.Empty); };
            options.Add((radio, item.Value.Trim()));
            Controls.Add(radio);
        }
    }

    /// <summary>選的選項改了（使用者點選或程式設定）</summary>
    public event EventHandler SelectedValueChanged;

    /// <summary>目前選的選項的值；沒選 = null。設定時找不到對應的值就全部不選</summary>
    public string SelectedValue
    {
        get => options.FirstOrDefault(o => o.Button.Checked).Value;
        set
        {
            foreach (var (button, optionValue) in options)
                button.Checked = value != null && optionValue == value;
        }
    }
}

/// <summary>
/// 文字標籤：設成標籤文字（恢復原本的文字）或空白時只顯示標籤；有值時顯示「標籤：值」；沒有標籤時只顯示值。
/// Value 是值本身（公式、取值用），Text 是畫面上看到的
/// </summary>
public sealed class ValueLabel : Label
{
    private readonly string caption;
    public ValueLabel(string caption) => this.caption = caption ?? "";

    /// <summary>帶進來的值（還沒帶值 = 空白）</summary>
    public string Value { get; private set; } = "";

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text
    {
        get => base.Text;
        set
        {
            value ??= "";
            Value = value == caption ? "" : value;
            base.Text = Value == "" || caption == "" ? (Value == "" ? caption : Value) : caption + "：" + Value;
            Invalidate();
        }
    }

    /// <summary>外框、直書（文字標籤的「外框」「直書」）；文字對齊（直書時是上下位置）</summary>
    public LabelBorder Border { get; init; }
    public bool Vertical { get; init; }
    public LabelAlign Align { get; init; }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!TextLabelLook.IsCustom(Border, Vertical))
        {
            base.OnPaint(e);
            return;
        }
        TextLabelLook.Draw(e.Graphics, ClientRectangle, Text, Font, Enabled ? ForeColor : SystemColors.GrayText,
                           TextLabelLook.FillOf(BackColor, Border), Border, Vertical, Align);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (TextLabelLook.IsCustom(Border, Vertical)) Invalidate();
    }
}

/// <summary>下拉選單的一個選項：存進資料庫的值，以及顯示的文字</summary>
public record ComboItem(string Value, string Text)
{
    /// <summary>選項 SQL 查出來的欄位名稱與這一列的值（多欄清單顯示、選取回傳對應用）；固定選項、空白選項 = null</summary>
    public IReadOnlyList<string> Columns { get; init; }
    public object[] Cells { get; init; }

    /// <summary>這一列的值（key = SQL 欄位名稱，不分大小寫）</summary>
    public Dictionary<string, object> Row
    {
        get
        {
            var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (Columns != null && Cells != null)
                for (int i = 0; i < Columns.Count && i < Cells.Length; i++) row.TryAdd(Columns[i], Cells[i]);
            return row;
        }
    }

    public override string ToString() => Text;
}

/// <summary>依欄位型別建立輸入控制項、取值、設值（執行畫面與單筆編輯視窗共用）</summary>
public static class InputHelper
{
    /// <param name="connectionString">下拉選單有「選項 SQL」時用來讀選項</param>
    public static Control CreateInput(FieldDefinition f, string connectionString = null)
    {
        switch (f.InputType)
        {
            case InputKind.下拉選單:
                return CreateCombo(f, connectionString);
            case InputKind.選項按鈕:
                return new RadioGroup(BuildItems(f, connectionString, withBlank: false));
            case InputKind.勾選框:
                return CreateCheckBox(f);
            case InputKind.日期選擇:
                return CreateDatePicker(f);
            case InputKind.文字標籤:
                // 文字標籤：沒有值顯示「標籤」，公式、SQL 的回傳對應帶進值時顯示「標籤：值」，沒有標籤就只顯示值（ValueLabel）
                var label = new ValueLabel(f.Label) { Border = f.LabelBorder, Vertical = f.Vertical, Align = f.TextAlignment };
                label.Text = f.Label ?? "";
                label.AutoEllipsis = true;
                label.BackColor = Color.Transparent;
                label.TextAlign = f.TextAlignment switch { LabelAlign.置中 => ContentAlignment.MiddleCenter, LabelAlign.靠右 => ContentAlignment.MiddleRight, _ => ContentAlignment.MiddleLeft };
                return label;
        }
        if (TypeHelper.IsBool(f.DataType))
            return new CheckBox();
        if (TypeHelper.IsDate(f.DataType))
            return CreateDatePicker(f);
        var tb = new TextBox { PlaceholderText = f.Placeholder ?? "" };
        if (TypeHelper.IsString(f.DataType) && f.MaxLength > 0) tb.MaxLength = f.MaxLength;
        if (TypeHelper.IsNumber(f.DataType)) tb.TextAlign = HorizontalAlignment.Right;
        if (TypeHelper.UsesThousands(f.DataType, f.IsKey))
        {
            // 金額欄位：顯示千分號；打完離開時也補上（存檔、公式都認得千分號）
            thousandInputs.AddOrUpdate(tb, null);
            tb.Leave += (s, e) =>
            {
                if (tb.ReadOnly) return;
                string text = TypeHelper.ReformatThousands(tb.Text);
                if (text != tb.Text) tb.Text = text;
            };
        }
        return tb;
    }

    /// <summary>
    /// 套用後台設定的字型、字體大小與底色（要在 RoundedStyle.Place 之前，文字框的高度才會依字體算）；
    /// baseFont = 畫面的字型，放大時沿用同一個字型
    /// </summary>
    public static void ApplyLook(FieldDefinition f, Control input, Font baseFont)
    {
        if (FontPick.IsSet(f.FontName, f.FontSize)) input.Font = FontPick.With(baseFont, f.FontName, f.FontSize);
        if (!f.BackColor.IsEmpty)
        {
            input.BackColor = f.BackColor;
            RoundedStyle.SetFill(input, f.BackColor);     // 圓角外框也用同一個底色
        }
    }

    /// <summary>勾選框打勾 / 沒打勾要存進非 bit 欄位的值</summary>
    private sealed record CheckValues(string Checked, string Unchecked);

    private static CheckBox CreateCheckBox(FieldDefinition f) => new()
    {
        Tag = new CheckValues(string.IsNullOrEmpty(f.CheckedValue) ? "1" : f.CheckedValue, f.UncheckedValue ?? "0"),
    };

    private const string DefaultDateFormat = "yyyyMMdd";

    /// <summary>
    /// 文字框裡的日期只顯示日期；記住原本的值，使用者沒改文字時取回原本的值（datetime 欄位的時間不會被存成 00:00）
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Tuple<string, DateTime>> shownDates = new();
    /// <summary>金額欄位的輸入框（SetValue 時加千分號）</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> thousandInputs = new();

    /// <summary>
    /// 日期選擇。date、datetime 欄位直接用日期；文字、數字欄位依「日期格式」轉成文字存取（Tag 放格式），
    /// 文字、數字欄位可以是空的，所以一定有「沒有日期」的勾選框
    /// </summary>
    private static DateTimePicker CreateDatePicker(FieldDefinition f)
    {
        bool nativeDate = TypeHelper.IsDate(f.DataType);
        string textFormat = string.IsNullOrWhiteSpace(f.DateFormat) ? DefaultDateFormat : f.DateFormat.Trim();
        return new DateTimePicker
        {
            // 一律只顯示日期；datetime 欄位原本的時間還留在 Value 裡，存檔時不會變成 00:00
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy/MM/dd",
            ShowCheckBox = nativeDate ? f.IsNullable : true,       // 取消勾選代表沒有日期
            Tag = nativeDate ? null : textFormat,
        };
    }

    /// <summary>
    /// 下拉選單：選項 = 固定選項 + 選項 SQL 查出來的。
    /// 允許 NULL（或可自行輸入）時，最上面多一個空白選項代表「不選」
    /// </summary>
    private static ComboBox CreateCombo(FieldDefinition f, string connectionString)
    {
        var cb = f.ItemsGrid ? new GridComboBox() : new ComboBox();
        cb.DropDownStyle = f.AllowFreeText ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
        cb.Items.AddRange(BuildItems(f, connectionString, withBlank: f.IsNullable || f.AllowFreeText).ToArray());
        return cb;
    }

    /// <summary>
    /// 選項 = 固定選項 + 選項 SQL 查出來的（下拉選單、選項按鈕共用）；withBlank = 最上面加空白選項。
    /// 選項 SQL 的 @名稱 由 valueOf 提供（畫面欄位的值），沒有的用系統參數（@登入帳號、@登入姓名），都沒有當 NULL
    /// </summary>
    public static List<ComboItem> BuildItems(FieldDefinition f, string connectionString, bool withBlank, Func<string, object> valueOf = null)
    {
        var items = new List<ComboItem>();
        if (withBlank) items.Add(new ComboItem("", ""));
        items.AddRange(ParseItems(f.Items));
        if (!string.IsNullOrWhiteSpace(f.ItemsSql) && !string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                var d = DbDialect.Of(connectionString);
                using var conn = d.Open(connectionString);
                var (sql, parameters) = d.PrepareUserSql(f.ItemsSql);
                using var cmd = d.CreateCommand(conn, sql);
                var valueOfParam = SysParams.With(name =>
                {
                    try { return valueOf?.Invoke(name); }
                    catch (FormatException) { return null; }             // 欄位還沒打完（格式不對）：當 NULL
                });
                foreach (var (name, parameter) in parameters)
                    d.AddParam(cmd, parameter, valueOfParam(name) ?? DBNull.Value);
                using var reader = cmd.ExecuteReader();
                var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
                while (reader.Read())
                {
                    var cells = new object[reader.FieldCount];
                    reader.GetValues(cells);
                    string value = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0)).Trim();
                    // 多欄清單：下拉選單上顯示第一欄（其他欄位在拉下來的表格裡看）；一般下拉：第二欄是顯示文字
                    string text = f.ItemsGrid ? GridComboBox.Format(cells[0])
                                : reader.FieldCount > 1 && !reader.IsDBNull(1) ? Convert.ToString(reader.GetValue(1)) : value;
                    items.Add(new ComboItem(value, text) { Columns = columns, Cells = cells });
                }
            }
            catch (Exception ex)
            {
                // 選項 SQL 寫錯時不擋住整個畫面，只在選單裡顯示錯誤
                items.Add(new ComboItem("", "（選項 SQL 錯誤：" + ex.Message + "）"));
            }
        }
        return items;
    }

    /// <summary>連動下拉：選項 SQL 用到畫面上其他欄位的下拉選單（SetValue 找不到值時先加進選項，等重查）</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, object> dependentCombos = new();

    /// <summary>
    /// 連動下拉：選項 SQL 有 @畫面欄位（例如 SELECT 代碼, 分類 FROM H職務工作分類 WHERE 職務 = @職務）的下拉選單，
    /// 那些欄位改了就用新的值重查選項。valueOf 取畫面上的值（也可以退回目前這筆資料）。
    /// 重查後原本選的值還在選項裡就維持；不在時，使用者正在改上層欄位就清空，否則（例如切換資料、帶預設值）先保留原本的值
    /// </summary>
    public static void AttachDependentItems(IReadOnlyDictionary<FieldDefinition, Control> inputs, string connectionString, Func<string, object> valueOf)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        foreach (var (f, input) in inputs)
        {
            if (input is not ComboBox combo || string.IsNullOrWhiteSpace(f.ItemsSql)) continue;
            var sources = ButtonRunner.ParameterNames(f.ItemsSql)
                .Select(name => inputs.FirstOrDefault(p => p.Key != f && p.Key.Column.Equals(name, StringComparison.OrdinalIgnoreCase)).Value)
                .Where(c => c != null).Distinct().ToList();
            if (sources.Count == 0) continue;
            dependentCombos.AddOrUpdate(combo, null);
            bool busy = false;
            void Requery()
            {
                if (busy) return;
                busy = true;
                try
                {
                    string current = combo.SelectedItem is ComboItem item ? item.Value : combo.DropDownStyle == ComboBoxStyle.DropDown ? combo.Text : "";
                    var items = BuildItems(f, connectionString, withBlank: f.IsNullable || f.AllowFreeText, valueOf);
                    combo.BeginUpdate();
                    combo.Items.Clear();
                    combo.Items.AddRange(items.ToArray());
                    combo.EndUpdate();
                    bool userEditing = sources.Any(c => c.ContainsFocus);
                    if (current != "" && (!userEditing || items.Any(i => i.Value.Trim() == current.Trim()))) SetValue(combo, current);
                    else SetValue(combo, null);
                }
                finally
                {
                    busy = false;
                }
            }
            // 打字時不要每個字都查一次：停下來 300 毫秒才重查
            var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (s, e) => { timer.Stop(); if (!combo.IsDisposed) Requery(); };
            combo.Disposed += (s, e) => timer.Dispose();
            foreach (var source in sources)
            {
                EventHandler changed = (s, e) => { timer.Stop(); timer.Start(); };
                source.TextChanged += changed;
                if (source is ComboBox sc) sc.SelectedIndexChanged += changed;
                if (source is DateTimePicker dtp) dtp.ValueChanged += changed;
                if (source is CheckBox cb) cb.CheckedChanged += changed;
            }
            Requery();
        }
    }

    /// <summary>解析固定選項：逗號或換行分隔，「值=顯示」或只有值</summary>
    public static IEnumerable<ComboItem> ParseItems(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (string part in text.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            yield return eq > 0 ? new ComboItem(part[..eq].Trim(), part[(eq + 1)..].Trim()) : new ComboItem(part, part);
        }
    }

    /// <summary>從控制項取值並轉成資料庫型別；格式不對時丟出含欄位名稱的訊息</summary>
    public static object GetValue(FieldDefinition f, Control c)
    {
        string text;
        switch (c)
        {
            case CheckBox cb:
                // bit 欄位直接存 true / false；其他欄位存「勾選時的值」「取消時的值」，再依欄位型別轉換
                if (TypeHelper.IsBool(f.DataType) || cb.Tag is not CheckValues values) return cb.Checked;
                text = cb.Checked ? values.Checked : values.Unchecked;
                break;
            case DateTimePicker dtp:
                if (TypeHelper.IsDate(f.DataType))
                {
                    if (dtp.ShowCheckBox && !dtp.Checked) return DBNull.Value;
                    return f.DataType == "date" ? dtp.Value.Date : dtp.Value;
                }
                // 文字、數字欄位：依日期格式轉成文字；沒有日期 = 空白（可 NULL 的文字欄位存 NULL）
                text = dtp.ShowCheckBox && !dtp.Checked ? "" : dtp.Value.ToString(dtp.Tag as string ?? DefaultDateFormat, CultureInfo.InvariantCulture);
                break;
            case RadioGroup radios:
                text = radios.SelectedValue ?? "";
                break;
            case ComboBox combo:
                // 選了選項就用選項的值；可自行輸入時沒選選項就用打的文字
                text = combo.SelectedItem is ComboItem item ? item.Value
                     : combo.DropDownStyle == ComboBoxStyle.DropDown ? combo.Text : "";
                break;
            default:
                if (shownDates.TryGetValue(c, out var shown) && shown.Item1 == c.Text && TypeHelper.IsDate(f.DataType)) return shown.Item2;
                text = c is ValueLabel valueLabel ? valueLabel.Value : c.Text;
                if (c is Label && text.Contains(',') && decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var labelNumber))
                    text = labelNumber.ToString(CultureInfo.InvariantCulture);
                break;
        }
        if (TypeHelper.IsString(f.DataType))
            return text == "" && f.IsNullable ? DBNull.Value : text;
        if (text.Trim() == "") return DBNull.Value;
        if (TypeHelper.IsBool(f.DataType))
            return text.Trim() is "1" or "Y" or "y" || text.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        try
        {
            return TypeHelper.Parse(text, f.DataType);
        }
        catch (Exception)
        {
            throw new FormatException($"「{f.Label}」的格式不正確：{text}");
        }
    }

    public static void SetValue(Control c, object value)
    {
        bool isNull = value == null || value == DBNull.Value;
        switch (c)
        {
            case CheckBox cb:
                if (isNull) cb.Checked = false;
                else if (value is bool flag) cb.Checked = flag;
                else if (cb.Tag is CheckValues values)
                    cb.Checked = Convert.ToString(value).Trim().Equals(values.Checked.Trim(), StringComparison.OrdinalIgnoreCase);
                else cb.Checked = Convert.ToBoolean(value);
                break;
            case DateTimePicker dtp:
            {
                // 文字、數字欄位存的是格式化的日期文字（Tag 放格式）：解析失敗或空白都當成沒有日期
                DateTime? date = null;
                if (!isNull && dtp.Tag is string format)
                {
                    if (DateTime.TryParseExact(Convert.ToString(value).Trim(), format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        date = parsed;
                }
                else if (!isNull)
                {
                    date = Convert.ToDateTime(value);
                }
                if (date == null)
                {
                    // 先設日期再取消勾選：設定 Value 時 DateTimePicker 會自動打勾，反過來的話空值又會變成有日期
                    dtp.Value = DateTime.Today;
                    if (dtp.ShowCheckBox) dtp.Checked = false;
                }
                else
                {
                    dtp.Value = date.Value;
                    if (dtp.ShowCheckBox) dtp.Checked = true;
                }
                break;
            }
            case RadioGroup radios:
                radios.SelectedValue = isNull ? null : (value is bool b2 ? (b2 ? "1" : "0") : Convert.ToString(value)).Trim();
                break;
            case ComboBox combo:
            {
                // 用值找選項（去掉 nchar 補的空白再比對）；找不到時，可自行輸入就直接顯示值
                string s = isNull ? "" : (value is bool b ? (b ? "1" : "0") : Convert.ToString(value)).Trim();
                int index = -1;
                for (int i = 0; i < combo.Items.Count; i++)
                    if (combo.Items[i] is ComboItem item && item.Value.Trim() == s) { index = i; break; }
                // 數字欄位：45800 和選項的 45800.00 是同一個值
                if (index < 0 && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                    for (int i = 0; i < combo.Items.Count; i++)
                        if (combo.Items[i] is ComboItem item && item.Value.Trim() != ""
                            && decimal.TryParse(item.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n == number) { index = i; break; }
                // 開窗選取帶回來的值、連動下拉（選項跟著別的欄位變）還沒重查到的值不在選項裡：加進選項，才顯示得出來
                if (index < 0 && s != "" && combo.DropDownStyle == ComboBoxStyle.DropDownList && (ButtonRunner.HasPicker(combo) || dependentCombos.TryGetValue(combo, out _)))
                    index = combo.Items.Add(new ComboItem(s, s));
                combo.SelectedIndex = index;
                if (index < 0 && combo.DropDownStyle == ComboBoxStyle.DropDown) combo.Text = s;
                break;
            }
            default:
                shownDates.Remove(c);
                if (value is DateTime dateValue)
                {
                    c.Text = dateValue.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
                    shownDates.Add(c, Tuple.Create(c.Text, dateValue));
                }
                else if (!isNull && value is decimal or double or float && thousandInputs.TryGetValue(c, out _)) c.Text = TypeHelper.Thousands(value);
                else if (!isNull && value is TimeSpan time) c.Text = TypeHelper.FormatTime(time);     // time 欄位顯示 HH:mm
                else c.Text = isNull ? "" : Convert.ToString(value);
                break;
        }
    }

    /// <summary>把 Grid 欄位轉成單筆編輯用的欄位定義（位置、寬度用編輯視窗版面）；readOnly = 只顯示不能改</summary>
    public static FieldDefinition FromGridColumn(GridColumnDefinition c, bool readOnly) => new()
    {
        Column = c.Column,
        DataType = c.DataType,
        MaxLength = c.MaxLength,
        IsNullable = c.IsNullable,
        IsIdentity = c.IsIdentity,
        IsKey = c.IsKey,
        Label = string.IsNullOrWhiteSpace(c.EditLabel) ? c.Header : c.EditLabel,
        Placeholder = c.EditPlaceholder,
        FontSize = c.EditFontSize,
        LabelFontSize = c.EditLabelFontSize,
        FontName = c.EditFontName,
        BackColorHtml = c.EditBackColorHtml,
        LabelColorHtml = c.EditLabelColorHtml,
        LabelWidth = c.EditLabelWidth > 0 ? c.EditLabelWidth : FieldBox.DefaultLabelWidth,
        InputType = c.EditInputType,
        Items = c.EditItems,
        ItemsSql = c.EditItemsSql,
        AllowFreeText = c.EditAllowFreeText,
        ItemsGrid = c.EditItemsGrid,
        ItemsReturn = c.EditItemsReturn,
        PickerForm = c.EditPickerForm,
        PickerParams = c.EditPickerParams,
        PickerReturn = c.EditPickerReturn,
        AfterSelectSql = c.EditAfterSelectSql,
        AfterSelectParams = c.EditAfterSelectParams,
        AfterSelectReturn = c.EditAfterSelectReturn,
        AfterShowSql = c.EditAfterShowSql,
        AfterShowParams = c.EditAfterShowParams,
        AfterShowReturn = c.EditAfterShowReturn,
        X = c.EditX,
        Y = c.EditY,
        DateFormat = c.EditDateFormat,
        NumberRule = c.EditNumberRule,
        DefaultValue = c.EditDefaultValue,
        UpdateValue = c.EditUpdateValue,
        IsReadOnly = c.EditReadOnly || c.HasFormula,     // 有公式的欄位由同一列的值算出來（寫回 Grid 那一列時重算）
        CheckedValue = string.IsNullOrEmpty(c.EditCheckedValue) ? "1" : c.EditCheckedValue,
        UncheckedValue = c.EditUncheckedValue ?? "0",
        Width = c.EditWidth > 0 ? c.EditWidth : Math.Clamp(c.Width, 120, 400),
        Height = c.EditHeight > 0 ? c.EditHeight : FieldDefinition.DefaultHeight,
        NoEntry = readOnly && !c.ScreenOnly,           // 畫面欄位不存檔，一直可以輸入
        QueryOnly = c.ScreenOnly,                      // 編輯視窗：不從資料帶值、不寫回資料庫
        Copies = c.EditCopies is { Count: > 0 } ? c.EditCopies : null,     // 同步複本（LayoutFields 一起放）
    };

    /// <summary>
    /// 依欄位的 X、Y 擺放「標籤 + 輸入框」（跟設計畫面上的欄位方塊同樣的幾何），
    /// 回傳每個欄位的輸入控制項；body 會加入這些控制項
    /// </summary>
    public static Dictionary<FieldDefinition, Control> LayoutFields(Control body, IEnumerable<FieldDefinition> fields, string connectionString = null)
    {
        var inputs = new Dictionary<FieldDefinition, Control>();
        Color labelColor = ColorText.LabelColor(body.BackColor);       // 底色深時標籤用白字
        foreach (var f in fields)
        {
            var input = PlaceField(body, f, connectionString, labelColor);
            inputs[f] = input;
            // 同步複本：另外放一個輸入框，值、唯讀、停用都跟原本的輸入框同步；
            // 不放進回傳的清單，讀值、存檔、執行後動作都只看原本那一個，所以只存一份
            foreach (var copy in f.Copies ?? Enumerable.Empty<EditFieldCopy>())
            {
                var copyInput = PlaceField(body, f.ForCopy(copy), connectionString, labelColor);
                copyInput.TabStop = false;                   // Tab / Enter 照原本的欄位順序跳，不經過複本
                InputSync.Link(input, copyInput);
            }
        }
        return inputs;
    }

    /// <summary>放一個欄位的標籤和輸入框，回傳輸入框</summary>
    private static Control PlaceField(Control body, FieldDefinition f, string connectionString, Color labelColor)
    {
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
            Control input = CreateInput(f, connectionString);
            if (input is RadioGroup) input.ForeColor = labelColor;
            if (f.IsTextLabel) input.ForeColor = f.LabelColorOr(labelColor);
            ApplyLook(f, input, body.Font);                  // 字體大小、底色
            RoundedStyle.Place(body, input, new Rectangle(f.X + f.LabelWidth + 4, f.Y, Math.Max(f.Width, 30), Math.Max(f.Height, FieldDefinition.DefaultHeight)));   // 圓角外觀
            return input;
        }
    }

    /// <summary>
    /// 輸入框的游標順序：照畫面位置由上而下、同一列由左而右（Y 差不到 12 點算同一列）；
    /// 文字標籤不算。順序同時寫進 TabIndex，按 Tab 也照這個順序
    /// </summary>
    public static List<Control> ApplyFocusOrder(IReadOnlyDictionary<FieldDefinition, Control> inputs)
    {
        var sorted = inputs.Where(p => !p.Key.IsTextLabel).OrderBy(p => p.Key.Y).ThenBy(p => p.Key.X).ToList();
        var rows = new List<List<KeyValuePair<FieldDefinition, Control>>>();
        foreach (var p in sorted)
        {
            if (rows.Count == 0 || p.Key.Y - rows[^1][0].Key.Y >= 12) rows.Add(new());
            rows[^1].Add(p);
        }
        var order = rows.SelectMany(r => r.OrderBy(p => p.Key.X)).Select(p => p.Value).ToList();
        for (int i = 0; i < order.Count; i++) order[i].TabIndex = i;
        return order;
    }

    /// <summary>這個輸入框現在可以輸入（看得到、沒停用、不是唯讀文字框）</summary>
    public static bool CanEnter(Control c) => c.Visible && c.Enabled && c is not Label && c is not TextBox { ReadOnly: true };

    /// <summary>游標放到第一個可以輸入的輸入框；都不能輸入時回傳 false</summary>
    public static bool FocusFirst(IReadOnlyList<Control> order)
    {
        var first = order.FirstOrDefault(CanEnter);
        first?.Focus();
        return first != null;
    }

    /// <summary>
    /// Enter 跳到下一個可以輸入的輸入框。回傳 true = 已經跳過去；false = 不處理（游標不在輸入框上、多行文字框要換行、
    /// 下拉選單展開中要選取），呼叫端照原本的方式處理；last = 已經是最後一個可以輸入的輸入框（沒有跳）
    /// </summary>
    public static bool FocusNext(IReadOnlyList<Control> order, out bool last)
    {
        last = false;
        int index = order.ToList().FindIndex(c => c.ContainsFocus);
        if (index < 0) return false;
        var c = order[index];
        if (c is TextBox { Multiline: true, AcceptsReturn: true, ReadOnly: false } || c is ComboBox { DroppedDown: true }) return false;
        var next = order.Skip(index + 1).FirstOrDefault(CanEnter);
        if (next == null)
        {
            last = true;
            return false;
        }
        next.Focus();
        if (next is TextBox tb) tb.SelectAll();
        return true;
    }

    /// <summary>欄位排版後需要的內容大小（右下角再留邊）</summary>
    public static Size ContentSize(IEnumerable<FieldDefinition> fields, int minWidth)
    {
        int w = minWidth, h = 60;
        foreach (var f in fields.SelectMany(f => (f.Copies ?? new List<EditFieldCopy>()).Select(f.ForCopy).Prepend(f)))     // 同步複本也算
        {
            w = Math.Max(w, f.X + f.LabelWidth + 4 + Math.Max(f.Width, 30) + 30);
            h = Math.Max(h, f.Y + Math.Max(f.Height, FieldDefinition.DefaultHeight) + 20);
        }
        return new Size(w, h);
    }
}
