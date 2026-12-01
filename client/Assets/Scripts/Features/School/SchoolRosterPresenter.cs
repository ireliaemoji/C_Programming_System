using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;

internal sealed class SchoolRosterPresenter
{
    private const string Instructions = "请提供 UTF-8 CSV 名单。补发和纠错每次处理一人。";
    private readonly SchoolRosterView view;
    private readonly SchoolRosterApi api;
    private readonly Action<IEnumerator> run;
    private readonly Action back;
    private int activation;
    private bool active, busy, issued;
    private string mode, detail, csv, review;

    internal SchoolRosterPresenter(SchoolRosterView view, SchoolRosterApi api, Action<IEnumerator> run, Action back)
    {
        this.view = view;
        this.api = api;
        this.run = run;
        this.back = back;
    }

    internal void Enter()
    {
        if (active) return;
        active = true;
        activation++;
        view.ModeChanged += SelectMode;
        view.InputChanged += InvalidatePreview;
        view.Preview += Preview;
        view.Confirm += Confirm;
        view.Back += back;
        Reset();
    }

    internal void Exit()
    {
        if (!active) return;
        active = false;
        activation++;
        view.ModeChanged -= SelectMode;
        view.InputChanged -= InvalidatePreview;
        view.Preview -= Preview;
        view.Confirm -= Confirm;
        view.Back -= back;
        Reset();
    }

    private void Reset()
    {
        busy = issued = false;
        mode = "import";
        csv = review = null;
        detail = "";
        view.ClearInput();
        Render(Instructions);
    }

    private void SelectMode(string value)
    {
        if (!active || busy || issued || value == mode) return;
        mode = value;
        InvalidatePreview();
    }

    private void InvalidatePreview()
    {
        if (!active || busy || issued) return;
        var needsPreview = !string.IsNullOrEmpty(detail);
        csv = review = null;
        detail = "";
        Render(needsPreview ? "输入已更改，请重新预览名单。" : Instructions);
    }

    private void Preview()
    {
        if (!active || busy) return;
        if (issued)
        {
            Reset();
            return;
        }
        csv = review = null;
        detail = "";
        try { csv = ReadCsv(view.Csv); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Render("读取名单失败，请检查文件路径、大小和 UTF-8 编码。");
            return;
        }
        if (string.IsNullOrEmpty(csv))
        {
            Render("请先输入名单 CSV。");
            return;
        }
        busy = true;
        Render("正在预览名单…");
        var current = activation;
        run(api.Preview(csv, mode, result =>
        {
            if (!IsCurrent(current)) return;
            busy = false;
            review = result.canCommit ? result.review : null;
            detail = string.Join("\n", result.rows.Select(row =>
                $"第 {row.line} 行 {row.studentNumber} {row.studentName} {row.administrativeClass} · {Status(row.status)}"));
            Render(review != null ? $"{result.school} · 请核对名单后确认发码。" : $"{result.school} · 请核对逐行状态或选择其他名单。");
        }, code => Failed(current, code, false)));
    }

    private void Confirm()
    {
        if (!active || busy) return;
        if (issued)
        {
            view.CopyOutput();
            Render("已复制发码清单，请分别交付给对应学生。");
            return;
        }
        if (review == null) return;
        busy = true;
        Render("正在确认发码…");
        var current = activation;
        run(api.Commit(csv, mode, review, result =>
        {
            if (!IsCurrent(current)) return;
            busy = false;
            issued = true;
            csv = review = null;
            view.ClearInput();
            detail = string.Join("\n", result.rows.Select(row => row.studentNumber + "  " + row.activationCode));
            Render($"{result.school} 已签发 {result.rows.Length} 个个人激活码，有效期 7 天。");
        }, code => Failed(current, code, true)));
    }

    private void Failed(int current, long code, bool commit)
    {
        if (!IsCurrent(current)) return;
        busy = false;
        csv = review = null;
        detail = "";
        Render(code switch
        {
            400 => "请检查 CSV 表头和数据格式。每批最多 500 人，补发与纠错每次处理一人。",
            403 => "当前账号需要学校名单管理授权。",
            409 => "名单状态已变化，请重新预览。",
            401 => "登录已失效，请重新登录。",
            _ => commit ? "发码结果未确认。请重新预览，如已发码但未收到清单，可逐人补发。" : "预览失败，请重试。"
        });
    }

    private bool IsCurrent(int current) => active && activation == current;
    private void Render(string message) => view.Render(mode, busy, review != null, issued, detail, message);

    private static string ReadCsv(string input)
    {
        var content = input.Trim();
        var filename = content.Trim('"');
        if (content.IndexOfAny(new[] { '\r', '\n' }) < 0 && filename.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var file = new FileInfo(filename);
            if (!file.Exists || file.Length > 1200000) throw new IOException("名单文件不存在或过大。");
            content = File.ReadAllText(file.FullName, new UTF8Encoding(false, true));
        }
        if (content.Length > 300000) throw new ArgumentException("名单内容过长。");
        return content;
    }

    private static string Status(string status) => status switch
    {
        "new" => "新增",
        "duplicate" => "重复，跳过",
        "conflict" => "学号资料冲突",
        "bound" => "已绑定，请交校方核对",
        "missing" => "名单中无此学号",
        "reissue" => "待补发",
        "correct" => "待纠错并换码",
        _ => "格式错误"
    };
}
