using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RunEverCs.Models;
using RunEverCs.Services;

namespace RunEverCs
{
    /// <summary>
    /// 写回器往返一致性自检：
    ///   解析 → 序列化 → 再解析 → 比对结构
    /// 并验证备份、回滚、原子写。
    /// 用法：RunEverCs.exe --selftest-writer &lt;menus.conf&gt; &lt;out.txt&gt;
    /// </summary>
    public static class WriterSelfTest
    {
        public static int Run(string[] args)
        {
            if (args.Length < 3) return 2;
            string conf = args[1];
            string outFile = args[2];

            var sb = new StringBuilder();
            int pass = 0, fail = 0;
            Action<bool, string, string> chk = (cond, label, extra) =>
            {
                if (cond) { pass++; sb.AppendLine("  OK   " + label); }
                else { fail++; sb.AppendLine("  FAIL " + label + (extra != "" ? "   <<< " + extra : "")); }
            };

            try
            {
                sb.AppendLine("=== 写回器往返一致性自检 ===");

                // ---- 1. 解析原文件 ----
                var p1 = new ConfParser(conf);
                p1.Parse();
                int g1 = p1.Groups.Count;
                int i1 = 0; foreach (var g in p1.Groups) i1 += g.Items.Count;
                sb.AppendLine("原文件: 分组=" + g1 + " 条目=" + i1);

                // ---- 2. 序列化 ----
                string text = MenuConfWriter.Serialize(p1.Groups);

                // ---- 3. 写到临时文件再解析 ----
                string tmpConf = Path.Combine(Path.GetDirectoryName(outFile), "writer-roundtrip.conf");
                File.WriteAllText(tmpConf, text, new UTF8Encoding(false));

                var p2 = new ConfParser(tmpConf);
                p2.Parse();
                int g2 = p2.Groups.Count;
                int i2 = 0; foreach (var g in p2.Groups) i2 += g.Items.Count;

                chk(g2 == g1, "往返：分组数一致 (" + g2 + " = " + g1 + ")", g2 + " vs " + g1);
                chk(i2 == i1, "往返：条目数一致 (" + i2 + " = " + i1 + ")", i2 + " vs " + i1);

                // ---- 4. 逐字段比对 ----
                int diffs = 0;
                for (int gi = 0; gi < Math.Min(g1, g2); gi++)
                {
                    var a = p1.Groups[gi];
                    var b = p2.Groups[gi];
                    if (a.Name != b.Name) { diffs++; sb.AppendLine("    分组名差异: [" + a.Name + "] vs [" + b.Name + "]"); }
                    if (a.Type != b.Type) { diffs++; sb.AppendLine("    分组类型差异: " + a.Name); }
                    if (string.Join(",", a.Keywords) != string.Join(",", b.Keywords))
                    {
                        diffs++;
                        sb.AppendLine("    关键词差异 [" + a.Name + "]: ["
                            + string.Join(",", a.Keywords) + "] vs [" + string.Join(",", b.Keywords) + "]");
                    }

                    for (int ii = 0; ii < Math.Min(a.Items.Count, b.Items.Count); ii++)
                    {
                        var x = a.Items[ii];
                        var y = b.Items[ii];
                        if (x.Title != y.Title) { diffs++; sb.AppendLine("    标题差异: [" + x.Title + "] vs [" + y.Title + "]"); }
                        if (x.Type != y.Type) { diffs++; sb.AppendLine("    类型差异 [" + x.Title + "]: " + x.Type + " vs " + y.Type); }
                        if (x.Flag != y.Flag) { diffs++; sb.AppendLine("    flag差异 [" + x.Title + "]: " + x.Flag + " vs " + y.Flag); }
                        if (x.Target != y.Target) { diffs++; sb.AppendLine("    目标差异 [" + x.Title + "]: [" + x.Target + "] vs [" + y.Target + "]"); }
                        if (x.Level != y.Level) { diffs++; sb.AppendLine("    层级差异 [" + x.Title + "]: " + x.Level + " vs " + y.Level); }
                        if (x.Hotkey != y.Hotkey) { diffs++; sb.AppendLine("    快捷键差异 [" + x.Title + "]: " + x.Hotkey + " vs " + y.Hotkey); }
                    }
                }
                chk(diffs == 0, "往返：全字段逐条一致（差异 " + diffs + " 处）",
                    diffs > 0 ? "见上方明细" : "");

                // ---- 5. 备份 + 磁阵写 + 回读校验（在副本上做，不动真文件）----
                string workDir = Path.Combine(Path.GetDirectoryName(outFile), "writer-test");
                if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
                Directory.CreateDirectory(workDir);
                string workConf = Path.Combine(workDir, "menus.conf");
                File.Copy(conf, workConf, true);

                var w = new MenuConfWriter(workConf);
                string msg;
                bool ok = w.Save(p2.Groups, out msg);
                chk(ok, "Save 成功（含回读校验）", msg);

                var baks = Directory.GetFiles(workDir, "menus.conf.bak.*");
                chk(baks.Length == 1, "生成 1 份备份", "实得 " + baks.Length);

                chk(!File.Exists(workConf + ".tmp"), "原子写：无 .tmp 残留", "");

                // 回读校验后的文件应仍可解析
                var p3 = new ConfParser(workConf);
                p3.Parse();
                chk(p3.Groups.Count == g1, "保存后回读分组数一致", p3.Groups.Count + " vs " + g1);

                // ---- 6. 修改后再存（模拟编辑）----
                p3.Groups[0].Items[0].Title = "★改过的标题";
                p3.Groups[0].Items[0].Target = @"C:\test path\prog.exe --flag";
                bool ok2 = w.Save(p3.Groups, out msg);
                chk(ok2, "二次保存成功", msg);

                var p4 = new ConfParser(workConf);
                p4.Parse();
                chk(p4.Groups[0].Items[0].Title == "★改过的标题",
                    "编辑生效：标题", p4.Groups[0].Items[0].Title);
                chk(p4.Groups[0].Items[0].Target == @"C:\test path\prog.exe --flag",
                    "编辑生效：含空格目标", p4.Groups[0].Items[0].Target);

                // ---- 7. 新增分组/条目 ----
                var ng = new MenuGroup { Name = "新分组", Type = GroupType.Ext };
                ng.Keywords.AddRange(new[] { "foo", "bar" });
                ng.Items.Add(new MenuItem { Title = "测试项", Type = ActionType.Action, Flag = ActionFlag.Show, Target = "echo hi", Level = 1 });
                p4.Groups.Add(ng);
                bool ok3 = w.Save(p4.Groups, out msg);
                chk(ok3, "新增分组保存成功", msg);

                var p5 = new ConfParser(workConf);
                p5.Parse();
                var last = p5.Groups[p5.Groups.Count - 1];
                chk(last.Name == "新分组" && last.Type == GroupType.Ext,
                    "新分组往返正确", last.Name + "/" + last.Type);
                chk(last.Keywords.Count == 2, "新分组关键词数=2", last.Keywords.Count.ToString());
                chk(last.Items.Count == 1 && last.Items[0].Flag == ActionFlag.Show,
                    "新条目 flag=show 往返正确",
                    last.Items.Count > 0 ? last.Items[0].Flag.ToString() : "无条目");

                // ---- 8. 占位符清单一致性（界面承诺的必须真的生效）----
                //   界面 MenuEditorPage.Placeholders 与执行器 Executor.ReplaceVars
                //   必须一一对应，否则界面会向用户承诺一个实际不生效的占位符。
                int phChecked = 0, phFail = 0;
                foreach (var kv in Views.MenuEditorPage.Placeholders)
                {
                    var t = new Executor.Task
                    {
                        Text = "TXT", Clipboard = "CLIP", WinTitle = "WIN", Proc = "PROC",
                        Files = new System.Collections.Generic.List<string> { "FILE" }
                    };
                    string outv = Executor.ReplaceVars(kv.Key, t);
                    phChecked++;
                    bool replaced = outv != kv.Key;   // 被替换过 = 真的生效
                    if (replaced) pass++;
                    else
                    {
                        phFail++; fail++;
                        sb.AppendLine("  FAIL 占位符 " + kv.Key + " 未被执行器替换（界面承诺了但无效）");
                    }
                }
                if (phFail == 0)
                    sb.AppendLine("  OK   占位符清单一致：" + phChecked + " 个全部被执行器替换 ✓");

                // ---- 9. TargetSplit 往返（v8b AC-B5）----
                //   编辑期把 Target 拆成「文件名 / 参数」两框只是视图 ⇒ 拆分口径必须与
                //   运行期一致。这里对 8 种形状断言 Join(Split(t)) 与期望拆分结果。
                //   ⚠ 2026-10-05 口径修订（用户定案）：支持"未加引号的含空格路径"。
                //     ① 路径**前后引号剥离**（两框里显示干净路径）；② 回拼时**含空白即套引号**。
                //     ⇒ 判据随之改变：带引号/不带引号的含空格路径都**不再与原文逐字节相同**
                //       （R3/R4 因引号剥离后再套回、恰好仍逐字节；R6/R9 套了引号 ⇒ 不逐字节）。
                //     ⇒ 非逐字节的判据从旧的"分词等价"改为 **二次拆分幂等**
                //       （旧判据在新口径下必假 —— `C:\a b\x.exe` 被套引号后分词天然不同，那正是修复目标）。
                sb.AppendLine();
                sb.AppendLine("--- 目标「文件名 / 参数」拆分往返（唯一口径 = TargetSplit.Split）---");
                Func<string, string, string, bool> idemOk = (joined, ef, ea) =>
                {
                    string f2, a2;
                    TargetSplit.Split(joined, out f2, out a2);
                    if (string.CompareOrdinal(f2, ef) != 0 || string.CompareOrdinal(a2, ea) != 0) return false;
                    return string.CompareOrdinal(TargetSplit.Join(f2, a2), joined) == 0;
                };
                Action<string, string, string, bool> rt = (input, expFile, expArgs, byteExact) =>
                {
                    string f, a;
                    TargetSplit.Split(input, out f, out a);
                    string joined = TargetSplit.Join(f, a);
                    bool fileOk = string.CompareOrdinal(f, expFile) == 0;
                    bool argsOk = string.CompareOrdinal(a, expArgs) == 0;
                    bool joinOk = byteExact
                        ? string.CompareOrdinal(joined, input) == 0
                        : idemOk(joined, f, a);
                    chk(fileOk && argsOk && joinOk,
                        "拆分往返（" + (byteExact ? "逐字节" : "幂等") + "）：「"
                        + (input.Length > 36 ? input.Substring(0, 36) + "…" : input) + "」",
                        "file=[" + f + "]/期望[" + expFile + "] args=[" + a + "]/期望[" + expArgs + "]");
                };
                rt("notepad.exe", "notepad.exe", "", true);                                        // R1
                rt("notepad.exe %file%", "notepad.exe", "%file%", true);                           // R2
                rt("\"C:\\Program Files\\My App\\prog.exe\" --flag \"a b.txt\"",                   // R3 带引号+参数
                    "C:\\Program Files\\My App\\prog.exe", "--flag \"a b.txt\"", true);
                rt("\"C:\\有 空格\\中文程序.exe\"",                                                 // R4 带引号无参数
                    "C:\\有 空格\\中文程序.exe", "", true);
                rt("  notepad.exe   ", "notepad.exe", "", false);                                  // R5 首尾空白
                rt("C:\\没有引号的 空格路径.exe", "C:\\没有引号的 空格路径.exe", "", false);          // R6 ★未加引号含空格（无参数）
                rt("notepad.exe --a   --b", "notepad.exe", "--a   --b", true);                      // R7 内部多空格
                rt("C:\\Program Files\\Listary\\Listary.exe -a",                                   // R9 ★用户实报形状（无引号含空格 + 参数）
                    "C:\\Program Files\\Listary\\Listary.exe", "-a", false);
                {
                    var bigSb = new StringBuilder();
                    for (int bi = 0; bi < 375; bi++) bigSb.Append("参数段 ");     // 恰好 1500 字符（含中文与空格）
                    string bigArg = bigSb.ToString();
                    rt("notepad.exe " + bigArg, "notepad.exe", bigArg, true);                       // R8
                    string bf2, ba2;
                    TargetSplit.Split("notepad.exe " + bigArg, out bf2, out ba2);
                    chk(ba2.Length == 1500 && string.CompareOrdinal(bf2, "notepad.exe") == 0,
                        "R8 超长参数（1500 字符）无截断 / 无 Substring 越界",
                        "args.Length=" + ba2.Length);
                }
                // AppliesTo：只有 run/action/open 拆两框（D-1）
                chk(TargetSplit.AppliesTo(ActionType.Run)
                    && TargetSplit.AppliesTo(ActionType.Action)
                    && TargetSplit.AppliesTo(ActionType.Open)
                    && !TargetSplit.AppliesTo(ActionType.Url)
                    && !TargetSplit.AppliesTo(ActionType.Send)
                    && !TargetSplit.AppliesTo(ActionType.Keys)
                    && !TargetSplit.AppliesTo(ActionType.Group),
                    "两框化范围 = 仅 run / action / open（url / send / keys / group 保持单框）", "");

                // ---- 10. 空目标 = 非法配置（D-5：报告、不静默、不硬拦）----
                sb.AppendLine();
                sb.AppendLine("--- 空目标非法配置（自检口径，I-4 风格）---");
                var dg = new MenuGroup { Name = "空目标组", Type = GroupType.Always };
                dg.Items.Add(new MenuItem { Title = "空目标条", Type = ActionType.Run, Target = "" });
                int emptyCount = CountEmptyTargets(new List<MenuGroup> { dg });
                chk(emptyCount == 1,
                    "非法配置检测：空目标条目被计入（第 " + emptyCount + " 条目标为空）",
                    "实得 " + emptyCount);
                sb.AppendLine("  [INFO] 现役 menus.conf 空目标条数 = " + CountEmptyTargets(p1.Groups)
                    + "（0 = 无非法配置；保存时不阻断、仅在状态行警告，见 MenuEditorPage.OnSave）");

                // ---- 分割线条目（一行 `---`）：解析 / 往返 / 缩进 / 不误判非法 ----
                {
                    string sepConf = Path.Combine(Path.GetDirectoryName(outFile), "writer-separator.conf");
                    string sepText = "! 组A  always\n"
                        + "   条目1  _1  | run  notepad.exe\n"
                        + "   ---\n"
                        + "   条目2  _2  | run  calc.exe\n"
                        + "\n"
                        + "! 组B  always\n"
                        + "   条目3  _3  | url  https://example.com\n"
                        + "   ---\n";
                    File.WriteAllText(sepConf, sepText, new UTF8Encoding(false));

                    var sp = new ConfParser(sepConf);
                    sp.Parse();
                    int sepCount = 0;
                    foreach (var g in sp.Groups)
                        foreach (var it in g.Items)
                            if (it.IsSeparator) sepCount++;
                    chk(sepCount == 2, "分割线：两条 `---` 被识别为 Separator（实得 " + sepCount + "）", "");

                    var firstSep = sp.Groups[0].Items.Find(x => x.IsSeparator);
                    chk(firstSep != null && firstSep.Level == 1,
                        "分割线：缩进决定 Level（3 空格 ⇒ Level=1）",
                        firstSep == null ? "未找到" : "Level=" + firstSep.Level);
                    chk(firstSep != null && firstSep.Title == "" && firstSep.Target == "",
                        "分割线：不带标题/目标", "");

                    string sepOut = MenuConfWriter.Serialize(sp.Groups);
                    // 逐行找 `---`（不依赖换行符风格：写入侧可能用 \r\n），断缩进 = Level*2+1 = 3
                    bool sepIndentOk = false;
                    foreach (var ln in sepOut.Replace("\r\n", "\n").Split('\n'))
                    {
                        if (ln.Trim() != "---") continue;
                        int lead = ln.Length - ln.TrimStart(' ').Length;
                        if (lead == 3) { sepIndentOk = true; break; }
                    }
                    chk(sepIndentOk, "分割线：序列化回写为缩进 3 空格的 `---`", "");

                    File.WriteAllText(sepConf, sepOut, new UTF8Encoding(false));
                    var sp2 = new ConfParser(sepConf);
                    sp2.Parse();
                    int sep2 = 0;
                    foreach (var g in sp2.Groups)
                        foreach (var it in g.Items)
                            if (it.IsSeparator) sep2++;
                    chk(sep2 == sepCount, "分割线：写回再解析数量守恒（" + sep2 + " = " + sepCount + "）", "");

                    chk(CountEmptyTargets(sp.Groups) == 0,
                        "分割线：不被计入「空目标非法配置」",
                        "实得 " + CountEmptyTargets(sp.Groups));

                    try { File.Delete(sepConf); } catch { }
                }

                // ---- 11. 写侧安全闸（2026-11-30 修 4 条：标题 #;/! · 分组名空白 · 标题 | · group 空标题）----
                //    口径 = 方案 A：**不改格式**，写盘前的结构校验拒绝保存并给出可读原因。
                //    每条都实测三样：①序列化出来长什么样（危害证据）②校验问题的码
                //    ③Save 必须返回 false 且**一个字节都没落盘**。
                sb.AppendLine();
                sb.AppendLine("--- 写侧安全闸（方案 A：写侧校验拒绝，格式与读侧零改动）---");
                {
                    string safetyDir = Path.Combine(Path.GetDirectoryName(outFile), "writer-safety");
                    if (Directory.Exists(safetyDir)) Directory.Delete(safetyDir, true);
                    Directory.CreateDirectory(safetyDir);

                    // 单个条目组（run 有目标 ⇒ 不触发"空目标"等其它问题，只留被测这一条）
                    Func<string, List<MenuGroup>> oneItem = (title) =>
                    {
                        var g = new MenuGroup { Name = "闸", Type = GroupType.Always };
                        g.Items.Add(new MenuItem
                        {
                            Title = title, Type = ActionType.Run, Target = "x.exe", Level = 0
                        });
                        return new List<MenuGroup> { g };
                    };

                    Action<string, List<MenuGroup>, string> gate = (label, groups, expectCode) =>
                    {
                        // 证据①：不做校验时写出来的是什么（危害形态）—— 直接取写侧同一个函数
                        string body = "";
                        if (groups != null && groups.Count > 0 && groups[0] != null)
                        {
                            body = MenuConfWriter.FormatGroup(groups[0]);
                            foreach (var it in groups[0].Items)
                                if (it != null) body += "  ⏎  " + MenuConfWriter.FormatItem(it);
                        }

                        var issues = MenuConfWriter.Validate(groups);
                        bool hasCode = false;
                        string codes = "";
                        foreach (var iss in issues)
                        {
                            if (codes.Length > 0) codes += ",";
                            codes += iss.Code;
                            if (iss.Code == expectCode) hasCode = true;
                        }

                        chk(hasCode, label + " ⇒ 校验命中 " + expectCode + "（实际码: " + codes + "）", codes);
                        sb.AppendLine("     序列化形态: 「" + body.Replace(" ", "·") + "」");

                        // 证据②：**绕过闸**把上面这条直接写盘，读回来会怎样（危害实测）
                        {
                            string hc = Path.Combine(safetyDir, "hazard-" + expectCode + ".conf");
                            string hText = MenuConfWriter.FormatGroup(groups[0]) + "\n";
                            foreach (var it in groups[0].Items)
                                if (it != null) hText += MenuConfWriter.FormatItem(it) + "\n";
                            File.WriteAllText(hc, hText, new UTF8Encoding(false));
                            string hazard;
                            try
                            {
                                var hp = new ConfParser(hc);
                                hp.Parse();
                                int hn = 0;
                                string firstTitle = "-";
                                foreach (var hg in hp.Groups)
                                    foreach (var hit in hg.Items)
                                    {
                                        if (hn == 0) firstTitle = "[" + hit.Title + "]";
                                        hn++;
                                    }
                                hazard = "回读 " + hp.Groups.Count + " 组 / " + hn + " 条，首条标题=" + firstTitle
                                    + "（模型 " + groups[0].Items.Count + " 条）";
                            }
                            catch (Exception hex)
                            {
                                hazard = "回读抛 " + hex.GetType().Name + ": " + hex.Message;
                            }
                            sb.AppendLine("     不给闸直接写盘 ⇒ " + hazard);
                            try { File.Delete(hc); } catch { }
                        }

                        // 证据③：Save 必须拒绝且不写盘
                        string pConf = Path.Combine(safetyDir, expectCode + ".conf");
                        if (File.Exists(pConf)) File.Delete(pConf);
                        string pMsg;
                        List<MenuStructureIssue> got;
                        bool pOk = new MenuConfWriter(pConf).Save(groups, out pMsg, out got);
                        chk(!pOk && !File.Exists(pConf),
                            label + " ⇒ Save 被拒且无落盘",
                            "ok=" + pOk + " file=" + File.Exists(pConf) + " msg=" + pMsg.Replace("\n", "  |  "));
                        if (got.Count > 0) sb.AppendLine("     报错原文: " + got[0].Where);
                    };

                    gate("mid1 标题以 # 开头", oneItem("#tag"), MenuStructureValidator.TitleLeadSymbol);
                    gate("mid1 标题以 ; 开头", oneItem(";tag"), MenuStructureValidator.TitleLeadSymbol);
                    gate("mid1 标题以 ! 开头", oneItem("!tag"), MenuStructureValidator.TitleLeadSymbol);

                    {
                        var g = new MenuGroup { Name = "my group", Type = GroupType.Folder };
                        g.Items.Add(new MenuItem { Title = "普通", Type = ActionType.Run, Target = "x.exe", Level = 0 });
                        gate("mid2 分组名含空格", new List<MenuGroup> { g },
                            MenuStructureValidator.GroupNameWhitespace);
                    }

                    gate("low3 标题含 |", oneItem("a|b"), MenuStructureValidator.TitleHasPipe);

                    {
                        var g = new MenuGroup { Name = "闸", Type = GroupType.Always };
                        g.Items.Add(new MenuItem { Title = "", Type = ActionType.Group, Level = 0 });
                        g.Items.Add(new MenuItem { Title = "子", Type = ActionType.Run, Target = "x.exe", Level = 1 });
                        gate("low4 group 空标题", new List<MenuGroup> { g },
                            MenuStructureValidator.EmptyGroupTitle);
                    }

                    // 反证：正常标题不受影响（闸不能把合法配置一起挡了）
                    {
                        string vConf = Path.Combine(safetyDir, "valid.conf");
                        string vMsg;
                        bool vOk = new MenuConfWriter(vConf).Save(oneItem("普通条目"), out vMsg);
                        chk(vOk && File.Exists(vConf), "反证：正常标题仍可保存（闸不过度拦截）", vMsg);

                        // 旧文件回归的读数（与改前基线对照的原始数字，比对写进 VERIFY）
                        int hi = 0;
                        foreach (var g in p1.Groups) hi += g.Items.Count;
                        sb.AppendLine("  [INFO] 历史配置解析 = 分组 " + p1.Groups.Count + " / 条目 " + hi
                            + "（改前基线：12 / 38）");
                    }
                }

                // ---- 清理测试目录 ----
                try { Directory.Delete(workDir, true); } catch { }

            }
            catch (Exception ex)
            {
                sb.AppendLine("异常: " + ex.Message + "\n" + ex.StackTrace);
                fail++;
            }

            sb.AppendLine();
            sb.AppendLine("=== 结果: 通过 " + pass + " / 失败 " + fail + " ===");
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return fail > 0 ? 1 : 0;
        }

        /// <summary>
        /// 目标为空的条目数 —— 自检侧的"非法配置"口径（D-5，与
        /// `MenuEditorPage.CountEmptyTargets` 同一判据：报告、不静默、不硬拦）。
        /// ★ `group` 类型（纯分组标题）目标**本来就空** ⇒ 不计入。
        /// </summary>
        private static int CountEmptyTargets(List<MenuGroup> groups)
        {
            int n = 0;
            if (groups == null) return 0;
            foreach (var g in groups)
            {
                if (g == null || g.Items == null) continue;
                foreach (var it in g.Items)
                {
                    if (it == null || it.Type == ActionType.Group) continue;
                    // 分割线没有目标天经地义（它不是执行条目），不能算"非法配置"
                    if (it.IsSeparator) continue;
                    if (string.IsNullOrEmpty(it.Target) || it.Target.Trim().Length == 0) n++;
                }
            }
            return n;
        }
    }
}
