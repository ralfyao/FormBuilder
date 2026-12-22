using System.ComponentModel;
using System.Drawing.Design;

namespace FormBuilder;

/// <summary>
/// 按鈕「畫面定義檔」的「…」：空白時開一個新的畫面設計視窗（拖資料表、欄位進來設計），存檔後檔名自動填回來；
/// 已經有填時照舊開選檔視窗，改選別的畫面
/// </summary>
public class TargetFormEditor : UITypeEditor
{
    public override UITypeEditorEditStyle GetEditStyle(ITypeDescriptorContext context) => UITypeEditorEditStyle.Modal;

    public override object EditValue(ITypeDescriptorContext context, IServiceProvider provider, object value)
    {
        var owner = Form.ActiveForm;
        string folder = null, connectionString = null;
        for (var f = owner; f != null; f = f.Owner)
            if (f is IPickerHost h)
            {
                folder ??= h.PickerFolder;
                connectionString ??= h.PickerConnectionString;
            }
        folder ??= FormDefinition.DefaultFolder;
        string current = value as string;

        if (string.IsNullOrWhiteSpace(current))
            return DesignerForm.DesignNewTarget(owner, connectionString, folder) ?? value;

        string path = ButtonRunner.ResolvePath(current.Trim(), folder);
        using var dlg = new OpenFileDialog
        {
            Filter = "畫面定義 (*.json)|*.json|所有檔案 (*.*)|*.*",
            InitialDirectory = Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir) ? dir : folder,
            FileName = Path.GetFileName(path),
        };
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.FileName : value;
    }
}
