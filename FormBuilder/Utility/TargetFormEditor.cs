using System.ComponentModel;
using System.Drawing.Design;

namespace FormBuilder;

/// <summary>
/// 按鈕「畫面定義檔」的「…」：空白時先問要開新畫面（開畫面設計視窗，存檔後檔名自動填回來）還是選既有的畫面；
/// 已經有填時直接開選檔視窗，改選別的畫面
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

        string path = null;
        if (string.IsNullOrWhiteSpace(current))
        {
            var create = new TaskDialogCommandLinkButton("開啟新畫面", "開一個新的畫面設計視窗，存檔後檔名自動填回來");
            var pick = new TaskDialogCommandLinkButton("選取既有的畫面", "從已經做好的畫面定義檔 (*.json) 選一個");
            var answer = AskSource(owner, create, pick);
            if (answer == create) return DesignerForm.DesignNewTarget(owner, connectionString, folder) ?? value;
            if (answer != pick) return value;              // 取消：維持空白
        }
        else path = ButtonRunner.ResolvePath(current.Trim(), folder);

        using var dlg = new OpenFileDialog
        {
            Filter = "畫面定義 (*.json)|*.json|所有檔案 (*.*)|*.*",
            InitialDirectory = Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir) ? dir : folder,
            FileName = Path.GetFileName(path) ?? "",
        };
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.FileName : value;
    }

    private static TaskDialogButton AskSource(Form owner, TaskDialogButton create, TaskDialogButton pick)
    {
        var page = new TaskDialogPage
        {
            Caption = "畫面定義檔",
            Heading = "請問要開啟新畫面，或是選取既有的畫面？",
            Buttons = { create, pick, TaskDialogButton.Cancel },
            DefaultButton = pick,
            AllowCancel = true,
        };
        return owner == null ? TaskDialog.ShowDialog(page) : TaskDialog.ShowDialog(owner, page);
    }
}
