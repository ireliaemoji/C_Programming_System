using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PrimeTween;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private const int PracticeGroupSize = 5;
    private enum PracticePhase { Loading, Unavailable, Selecting, Checking, RetryRequest, Incorrect, Correct, Finished, ReviewBook, History }

    private PracticeQuestion[] practicePool = Array.Empty<PracticeQuestion>();
    private PracticeQuestion[] reviewBook = Array.Empty<PracticeQuestion>();
    private string practiceExplanation;
    private bool showingReviewBook;
    private bool showingPracticeHistory;
    private PracticeItem[] practiceGroup = Array.Empty<PracticeItem>();
    private int practiceOffset, practiceIndex, practiceSelection, practiceGeneration;
    private PracticePhase practicePhase = PracticePhase.Unavailable;
    private string practiceNotice;
    private AudioClip practiceSuccessClip;
    private bool guestPractice;
    private Button downloadPracticePack;
    private Button topicFilter, difficultyFilter, favoriteFilter, toggleFavorite;
    private InputField practiceTextAnswer;
    private PracticeQuestion[] practiceCatalog = Array.Empty<PracticeQuestion>();
    private string practiceTopic;
    private int practiceDifficulty;
    private bool favoritesOnly, favoriteSaving;
    private static readonly string[] DifficultyLabels = { "全部难度", "基础", "进阶", "挑战" };
    private bool downloadingPracticePack;
    private PracticePack activeClassPack;
    private float nextClassPackCheck;
    private PracticeQuestion[] downloadedPracticeQuestions = Array.Empty<PracticeQuestion>();
    private string practicePackScope, practicePackPath;
    private const string GuestRecordKey = "CExam.GuestPractice.v1";
    private const string GuestRecordPrefix = "CExam.GuestPractice.Question.";

    private static readonly PracticeQuestion[] GuestQuestions =
    {
        new() { id = 1, stem = "哪个声明是合法的 C 语言 main 函数声明？", optionA = "void main()", optionB = "int main(void)", optionC = "main()", optionD = "function main()", correctOption = 2, explanation = "int main(void) 表示不接收参数，并返回整数退出状态。" },
        new() { id = 2, stem = "哪个标准库函数用于格式化输出？", optionA = "scanf", optionB = "printf", optionC = "malloc", optionD = "strlen", correctOption = 2, explanation = "printf 根据格式字符串向标准输出写入内容。" },
        new() { id = 3, stem = "表达式 2 + 3 * 4 的结果是什么？", optionA = "20", optionB = "14", optionC = "24", optionD = "9", correctOption = 2, explanation = "乘法优先级高于加法，先算 3 × 4。" },
        new() { id = 4, stem = "声明 int a[4] 后，最后一个元素的下标是？", optionA = "0", optionB = "1", optionC = "3", optionD = "4", correctOption = 3, explanation = "C 数组的下标从 0 开始，四个元素的下标为 0 到 3。" },
        new() { id = 5, stem = "在 C 语言中，哪个运算符用于判断两个值是否相等？", optionA = "=", optionB = "!=", optionC = "<=", optionD = "==", correctOption = 4, explanation = "== 比较相等，= 执行赋值。" }
    };

    private void BindPractice(UiPracticePage view)
    {
        downloadPracticePack = view.review.transform.parent.Find("DownloadPracticePack").GetComponent<Button>();
        var controls = view.review.transform.parent;
        topicFilter = controls.Find("TopicFilter").GetComponent<Button>();
        difficultyFilter = controls.Find("DifficultyFilter").GetComponent<Button>();
        favoriteFilter = controls.Find("FavoriteFilter").GetComponent<Button>();
        toggleFavorite = controls.Find("ToggleFavorite").GetComponent<Button>();
        practiceTextAnswer = view.stem.transform.parent.Find("PracticeTextAnswer").GetComponent<InputField>();
        topicFilter.onClick.AddListener(() =>
        {
            var topics = new[] { "" }.Concat(practiceCatalog.Select(q => q.topic)
                .Where(topic => !string.IsNullOrEmpty(topic)).Distinct().OrderBy(topic => topic)).ToArray();
            practiceTopic = topics[(Array.IndexOf(topics, practiceTopic ?? "") + 1) % topics.Length];
            StartFilteredPractice();
        });
        difficultyFilter.onClick.AddListener(() =>
        {
            practiceDifficulty = (practiceDifficulty + 1) % DifficultyLabels.Length;
            StartFilteredPractice();
        });
        favoriteFilter.onClick.AddListener(() =>
        {
            favoritesOnly = !favoritesOnly;
            StartFilteredPractice();
        });
        toggleFavorite.onClick.AddListener(() => StartCoroutine(ChangePracticeFavorite()));
        practiceTextAnswer.onValueChanged.AddListener(value =>
        {
            if (practicePhase == PracticePhase.Selecting) view.confirm.interactable = !string.IsNullOrWhiteSpace(value);
        });
        downloadPracticePack.gameObject.SetActive(false);
        downloadPracticePack.onClick.AddListener(() => StartCoroutine(guestPractice ? DownloadPracticePack() : LoadPracticeHistory()));
        for (var i = 0; i < view.options.Length; i++)
        {
            var option = i + 1;
            view.options[i].onClick.AddListener(() =>
            {
                if (practicePhase != PracticePhase.Selecting) return;
                practiceSelection = option;
                practicePhase = PracticePhase.Selecting;
                practiceNotice = "";
                RenderPractice();
            });
        }
        view.confirm.onClick.AddListener(() =>
        {
            if (practicePhase == PracticePhase.Unavailable)
                StartCoroutine(showingPracticeHistory ? LoadPracticeHistory(practiceHistoryBefore)
                    : showingReviewBook ? LoadReviewBook() : LoadPractice());
            else
                StartCoroutine(CheckPracticeAnswer());
        });
        view.review.onClick.AddListener(() =>
        {
            if (showingReviewBook || showingPracticeHistory)
                StartCoroutine(LoadPractice());
            else
                StartCoroutine(LoadReviewBook());
        });
        view.retry.onClick.AddListener(RetryPractice);
        view.next.onClick.AddListener(AdvancePractice);
        view.home.onClick.AddListener(() => QueueUi(() =>
        {
            if (guestPractice) ShowLogin();
            else ShowStudentHome();
        }));
    }

    private void OpenGuestPractice()
    {
        if (currentPage != UiPage.Login || accounts.Busy || !string.IsNullOrEmpty(token)) return;
        guestPractice = true;
        using var hash = SHA256.Create();
        practicePackScope = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(baseUrl.TrimEnd('/')))).Replace("-", "");
        practicePackPath = Path.Combine(Application.persistentDataPath, "PracticePacks", practicePackScope + ".json");
        downloadedPracticeQuestions = ReadCachedPracticePack();
        ShowPage(UiPage.Practice);
        var layout = uiRoot.View;
        layout.navigation.SetActive(false);
        layout.avatar.gameObject.SetActive(false);
        layout.title.text = "游客练习";
        layout.userName.text = "游客";
        SetStatus("练习记录保存在此设备。");
        StartCoroutine(LoadPractice());
    }

    private void OpenPractice()
    {
        if (role != "Student" || examSession.Exam != null || startingExam) return;
        if (uiRoot.View.practice.gameObject.activeInHierarchy) return;
        ShowPage(UiPage.Practice);
        StartCoroutine(LoadPractice());
    }

    private IEnumerator LoadPractice()
    {
        if (practicePhase == PracticePhase.Loading) yield break;
        activeClassPack = null;
        showingPracticeHistory = false;
        showingReviewBook = false;
        if (guestPractice)
        {
            practicePool = GuestQuestions.Concat(downloadedPracticeQuestions).ToArray();
            practiceOffset = 0;
            StartNextPracticeGroup();
            yield break;
        }
        var generation = ++practiceGeneration;
        practicePhase = PracticePhase.Loading;
        practiceNotice = "正在加载练习题…";
        RenderPractice();

        yield return Send("/api/practice-catalog", null, "GET", token, response =>
        {
            if (generation != practiceGeneration) return;
            var data = JsonUtility.FromJson<PracticeEnvelope>($"{{\"items\":{response}}}");
            practiceCatalog = data?.items ?? Array.Empty<PracticeQuestion>();
            StartFilteredPractice();
        }, code =>
        {
            if (generation == practiceGeneration && code != 401)
            {
                if (code == 0 && TryStartCachedClassPack()) return;
                ShowPracticeUnavailable("加载失败，请检查网络后重试。");
            }
        }, showError: false);
    }

    private void StartFilteredPractice()
    {
        practicePool = practiceCatalog.Where(q => (string.IsNullOrEmpty(practiceTopic) || q.topic == practiceTopic) &&
            (practiceDifficulty == 0 || q.difficulty == practiceDifficulty) && (!favoritesOnly || q.favorite)).ToArray();
        if (practicePool.Length == 0)
        {
            ShowPracticeUnavailable("暂无符合条件的题目。");
            return;
        }
        for (var index = practicePool.Length - 1; index > 0; index--)
        {
            var next = UnityEngine.Random.Range(0, index + 1);
            (practicePool[index], practicePool[next]) = (practicePool[next], practicePool[index]);
        }
        practiceOffset = 0;
        StartNextPracticeGroup();
    }

    private IEnumerator ChangePracticeFavorite()
    {
        if (favoriteSaving || guestPractice || showingReviewBook || showingPracticeHistory ||
            practicePhase != PracticePhase.Selecting) yield break;
        var question = practiceGroup[practiceIndex].question;
        var favorite = !question.favorite;
        var generation = practiceGeneration;
        favoriteSaving = true;
        RenderPractice();
        yield return Send($"/api/practice-catalog/{question.id}/favorite",
            JsonUtility.ToJson(new FavoriteRequest { favorite = favorite }), "PUT", token, _ =>
            {
                question.favorite = favorite;
                if (generation == practiceGeneration) SetStatus(favorite ? "已收藏。" : "已取消收藏。");
            });
        favoriteSaving = false;
        if (generation == practiceGeneration && currentPage == UiPage.Practice) RenderPractice();
    }

    private IEnumerator LoadReviewBook()
    {
        if (practicePhase == PracticePhase.Loading || practicePhase == PracticePhase.Checking) yield break;
        showingPracticeHistory = false;
        showingReviewBook = true;
        if (guestPractice)
        {
            reviewBook = GuestQuestions.Concat(downloadedPracticeQuestions)
                .Select(q => (question: q, state: ReadGuestCorrection(q)))
                .Where(item => item.state >= 0)
                .Select(item => item.question.ForReview(item.state == 1)).ToArray();
            practicePhase = PracticePhase.ReviewBook;
            practiceNotice = "";
            RenderPractice();
            yield break;
        }
        var generation = ++practiceGeneration;
        practicePhase = PracticePhase.Loading;
        practiceNotice = "正在加载错题本…";
        RenderPractice();
        yield return Send("/api/practice-review", null, "GET", token, response =>
        {
            if (generation != practiceGeneration) return;
            reviewBook = JsonUtility.FromJson<PracticeEnvelope>($"{{\"items\":{response}}}")?.items
                ?? Array.Empty<PracticeQuestion>();
            practicePhase = PracticePhase.ReviewBook;
            practiceNotice = "";
            RenderPractice();
        }, code =>
        {
            if (generation == practiceGeneration && code != 401)
                ShowPracticeUnavailable("错题本加载失败，请重试。");
        }, showError: false);
    }

    private void ShowPracticeUnavailable(string message)
    {
        practicePhase = PracticePhase.Unavailable;
        practiceNotice = message;
        RenderPractice();
    }

    private void StartNextPracticeGroup()
    {
        if (practiceOffset >= practicePool.Length) practiceOffset = 0;
        var questions = practicePool.Skip(practiceOffset).Take(PracticeGroupSize).ToArray();
        practiceOffset += questions.Length;
        StartPracticeGroup(questions);
    }

    private void StartPracticeGroup(PracticeQuestion[] questions)
    {
        practiceGroup = questions.Select(question => new PracticeItem { question = question }).ToArray();
        practiceIndex = 0;
        practiceTextAnswer.SetTextWithoutNotify("");
        SelectPracticeAnswer();
    }

    private void SelectPracticeAnswer()
    {
        practiceSelection = 0;
        practiceExplanation = "";
        practicePhase = PracticePhase.Selecting;
        practiceNotice = "";
        RenderPractice();
    }

    private IEnumerator CheckPracticeAnswer()
    {
        if (activeClassPack != null && !CheckClassPackExpiry()) yield break;
        if (practicePhase == PracticePhase.RetryRequest)
        {
            if (!practiceSyncBusy) yield return SyncPracticeAnswer();
            yield break;
        }
        if (practicePhase == PracticePhase.Selecting && IsTextPractice(practiceGroup[practiceIndex].question))
        {
            yield return CheckTextPractice(practiceGroup[practiceIndex]);
            yield break;
        }
        if (practicePhase != PracticePhase.Selecting || practiceSelection == 0) yield break;
        var item = practiceGroup[practiceIndex];
        if (guestPractice || activeClassPack != null)
        {
            var question = item.question;
            var correct = practiceSelection == question.correctOption;
            if (activeClassPack != null)
            {
                ApplyPracticeAnswer(item, new PracticeAnswer
                {
                    questionId = question.id, isCorrect = correct,
                    correctOption = question.correctOption, explanation = question.explanation
                });
                yield break;
            }
            var key = GuestQuestionKey(question);
            var record = LoadGuestRecord();
            if (!correct || ReadGuestCorrection(question) >= 0)
            {
                var entries = record.corrections ?? Array.Empty<GuestCorrection>();
                var entry = entries.FirstOrDefault(item => item.key == key);
                if (entry == null)
                    record.corrections = entries.Append(new GuestCorrection { key = key, corrected = correct }).ToArray();
                else entry.corrected = correct;
            }
            record.answered++;
            if (correct) record.correct++;
            SaveGuestRecord(record);
            ApplyPracticeAnswer(item, new PracticeAnswer
            {
                questionId = question.id, isCorrect = correct,
                correctOption = question.correctOption, explanation = question.explanation
            });
            yield break;
        }
        if (item.pendingId == null)
        {
            var entry = new PendingPracticeAnswer
            {
                questionId = item.question.id, selectedOption = practiceSelection,
                submissionId = Guid.NewGuid().ToString("D"), revision = item.question.revision
            };
            pendingPractice.Add(entry);
            if (!SavePracticeSync())
            {
                pendingPractice.RemoveAt(pendingPractice.Count - 1);
                practiceNotice = "无法保存待同步作答，请重试。";
                RenderPractice();
                yield break;
            }
            item.pendingId = entry.submissionId;
        }
        practicePhase = PracticePhase.Checking;
        practiceNotice = "正在判题…";
        RenderPractice();
        if (practiceSyncBusy)
            ShowPracticeRetry();
        else
            yield return SyncPracticeAnswer();
    }

    private static bool IsTextPractice(PracticeQuestion question) =>
        question?.questionType is FillBlank or ProgramQuestion;

    private IEnumerator CheckTextPractice(PracticeItem item)
    {
        var content = practiceTextAnswer.text;
        if (string.IsNullOrWhiteSpace(content)) yield break;
        var entry = new PendingPracticeAnswer
        {
            questionId = item.question.id, answer = content, submissionId = Guid.NewGuid().ToString("D")
        };
        pendingPractice.Add(entry);
        if (!SavePracticeSync())
        {
            pendingPractice.RemoveAt(pendingPractice.Count - 1);
            SetStatus("无法保存待同步作答，请重试。");
            yield break;
        }
        item.pendingId = entry.submissionId;
        practicePhase = PracticePhase.Checking;
        practiceNotice = item.question.questionType == ProgramQuestion ? "正在评测程序…" : "正在判题…";
        RenderPractice();
        if (practiceSyncBusy) ShowPracticeRetry();
        else yield return SyncPracticeAnswer();
    }

    private void ApplyPracticeAnswer(PracticeItem item, PracticeAnswer answer)
    {
        if (IsTextPractice(item.question))
        {
            practiceExplanation = item.question.questionType == FillBlank
                ? "可接受答案\n" + string.Join("\n", answer.acceptedAnswers ?? Array.Empty<string>())
                : JudgeLabel(answer.judgeStatus) + "\n" + string.Join("\n",
                    (answer.testResults ?? Array.Empty<CaseResultDto>()).Select(test => $"用例 {test.number}　{JudgeLabel(test.status)}"));
            if (!string.IsNullOrWhiteSpace(answer.explanation)) practiceExplanation += "\n\n" + answer.explanation;
        }
        if (answer.correctOption >= 1 && answer.correctOption <= 4)
        {
            var question = item.question;
            var options = new[] { question.optionA, question.optionB, question.optionC, question.optionD };
            practiceExplanation = $"正确答案  {(char)('A' + answer.correctOption - 1)}. {options[answer.correctOption - 1]}";
            if (!string.IsNullOrWhiteSpace(answer.explanation)) practiceExplanation += "\n\n" + answer.explanation;
        }
        item.firstCorrect ??= answer.isCorrect;
        item.correct = answer.isCorrect;
        practicePhase = item.correct ? PracticePhase.Correct : PracticePhase.Incorrect;
        practiceNotice = item.correct
            ? (item.firstCorrect == true ? "答对了" : "订正成功")
            : "这题可以再想想。";
        RenderPractice();
        if (item.correct) PlayPracticeFeedback();
    }

    private GuestRecord guestRecord;
    private static string GuestRecordPath => Path.Combine(Application.persistentDataPath, "PracticePacks", "guest-record-v1.json");

    private GuestRecord LoadGuestRecord()
    {
        if (guestRecord != null) return guestRecord;
        try
        {
            var json = File.Exists(GuestRecordPath) ? File.ReadAllText(GuestRecordPath) : PlayerPrefs.GetString(GuestRecordKey, "{}");
            return guestRecord = JsonUtility.FromJson<GuestRecord>(json) ?? new GuestRecord();
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
        {
            Debug.LogWarning("无法读取游客练习记录。");
            return guestRecord = new GuestRecord();
        }
    }

    private void SaveGuestRecord(GuestRecord record)
    {
        var path = GuestRecordPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", JsonUtility.ToJson(record));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            SetStatus("游客练习记录暂时无法保存。");
        }
    }

    private int ReadGuestCorrection(PracticeQuestion question)
    {
        var key = GuestQuestionKey(question);
        var entry = LoadGuestRecord().corrections?.FirstOrDefault(item => item?.key == key);
        return entry != null ? (entry.corrected ? 1 : 0) : PlayerPrefs.GetInt(key, -1);
    }

    private string GuestQuestionKey(PracticeQuestion question) => question.downloaded
        ? $"CExam.GuestPractice.Pack.{practicePackScope}.{question.id}"
        : GuestRecordPrefix + question.id;

    private PracticeQuestion[] ReadCachedPracticePack()
    {
        try
        {
            if (File.Exists(practicePackPath) &&
                ParsePracticePack(File.ReadAllText(practicePackPath), allowLegacyCache: true) is { } pack)
                return pack.items;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            Debug.LogWarning("无法读取离线练习题包。");
        }
        return Array.Empty<PracticeQuestion>();
    }

    private static PracticePack ParsePracticePack(string json, bool allowLegacyCache = false, long expectedUser = 0)
    {
        PracticePack pack;
        try
        {
            pack = JsonUtility.FromJson<PracticePack>(json);
            if (pack == null || !IsPracticeHash(pack.version)) return null;
            if (pack.schemaVersion is 2 or 3)
            {
                if ((expectedUser == 0 && (pack.schemaVersion != 2 || pack.packId != "public-single-choice")) ||
                    (expectedUser > 0 && pack.schemaVersion != 3) || pack.payload == null ||
                    pack.sizeBytes < 2 || !IsPracticeHash(pack.contentHash)) return null;
                var bytes = Convert.FromBase64String(pack.payload);
                if (bytes.Length != pack.sizeBytes) return null;
                using var sha = SHA256.Create();
                var digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
                if (!string.Equals(digest, pack.contentHash, StringComparison.OrdinalIgnoreCase)) return null;
                var items = new UTF8Encoding(false, true).GetString(bytes);
                if (pack.schemaVersion == 3)
                {
                    var body = JsonUtility.FromJson<PracticePack>(items);
                    if (body == null || body.userId != expectedUser || body.classId <= 0 ||
                        pack.packId != $"class-{body.classId}" ||
                        body.expiresAtUnix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
                    pack.expiresAtUnix = body.expiresAtUnix;
                    pack.items = body.items;
                }
                else pack.items = JsonUtility.FromJson<PracticeEnvelope>($"{{\"items\":{items}}}")?.items;
            }
            else if (expectedUser > 0 || !allowLegacyCache || pack.schemaVersion != 1) return null;
        }
        catch (Exception error) when (error is ArgumentException || error is FormatException) { return null; }
        if (pack.items == null) return null;
        var ids = new System.Collections.Generic.HashSet<long>();
        foreach (var question in pack.items)
        {
            if (question == null || question.id <= 0 || !ids.Add(question.id) ||
                question.correctOption < 1 || question.correctOption > 4 || string.IsNullOrWhiteSpace(question.stem) ||
                string.IsNullOrWhiteSpace(question.optionA) || string.IsNullOrWhiteSpace(question.optionB) ||
                string.IsNullOrWhiteSpace(question.optionC) || string.IsNullOrWhiteSpace(question.optionD)) return null;
            question.downloaded = true;
        }
        return pack;
    }

    private static bool IsPracticeHash(string value) => value?.Length == 64 && value.All(Uri.IsHexDigit);

    private bool TryStartCachedClassPack()
    {
        try
        {
            if (classPackPath == null || !File.Exists(classPackPath)) return false;
            var pack = ParsePracticePack(File.ReadAllText(classPackPath), expectedUser: practiceAccountId);
            if (pack?.items?.Length > 0)
            {
                StartClassPack(pack);
                return true;
            }
            File.Delete(classPackPath);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            Debug.LogWarning("无法读取班级离线题包。");
        }
        return false;
    }

    private void StartClassPack(PracticePack pack)
    {
        activeClassPack = pack;
        nextClassPackCheck = Time.unscaledTime + 30f;
        showingPracticeHistory = false;
        showingReviewBook = false;
        practicePool = pack.items;
        practiceOffset = 0;
        StartNextPracticeGroup();
        SetStatus("正在使用班级离线题包。");
    }

    private bool CheckClassPackExpiry()
    {
        if (activeClassPack == null || activeClassPack.expiresAtUnix > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return true;
        activeClassPack = null;
        practiceGroup = Array.Empty<PracticeItem>();
        practicePool = Array.Empty<PracticeQuestion>();
        ShowPracticeUnavailable("班级题包已过期，请联网重新下载。");
        return false;
    }

    private void TickClassPack()
    {
        if (activeClassPack == null || !CheckClassPackExpiry() || downloadingPracticePack ||
            Time.unscaledTime < nextClassPackCheck) return;
        nextClassPackCheck = Time.unscaledTime + 30f;
        StartCoroutine(DownloadClassPack(validateOnly: true));
    }

    private void ApplyClassPack(string json, string path, bool validateOnly)
    {
        var pack = ParsePracticePack(json, expectedUser: practiceAccountId);
        if (pack?.items == null || pack.items.Length == 0) return;
        if (validateOnly && activeClassPack == null) return;
        var renewing = validateOnly && activeClassPack.version == pack.version;
        if (renewing && pack.expiresAtUnix <= activeClassPack.expiresAtUnix) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path + ".tmp", json);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            SetStatus("班级题包未能保存。");
            return;
        }
        if (renewing) activeClassPack.expiresAtUnix = pack.expiresAtUnix;
        else StartClassPack(pack);
    }

    private IEnumerator DownloadClassPack(bool validateOnly = false)
    {
        if (downloadingPracticePack || practiceAccountId <= 0 || classPackPath == null) yield break;
        var generation = practiceGeneration;
        var path = classPackPath;
        downloadingPracticePack = true;
        if (!validateOnly) SetStatus("正在检查班级题包授权…");
        yield return Send("/api/practice-catalog/class-pack", null, "GET", token, json =>
        {
            if (generation != practiceGeneration) return;
            ApplyClassPack(json, path, validateOnly);
        }, code =>
        {
            if (generation != practiceGeneration || code == 401) return;
            if (code == 0 && (validateOnly || TryStartCachedClassPack())) return;
            if (code is 403 or 404)
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Debug.LogWarning("无法删除班级题包缓存。");
                }
                activeClassPack = null;
                practiceGroup = Array.Empty<PracticeItem>();
                practicePool = Array.Empty<PracticeQuestion>();
                ShowPracticeUnavailable("当前账号没有可下载的班级题包。");
                return;
            }
            if (!validateOnly) SetStatus("班级题包授权检查失败，请重试。");
        }, showError: false);
        downloadingPracticePack = false;
        if (currentPage == UiPage.Practice)
            UpdatePracticeDownloadButton();
    }

    private void UpdatePracticeDownloadButton()
    {
        downloadPracticePack.interactable = !downloadingPracticePack &&
            practicePhase is not (PracticePhase.Loading or PracticePhase.Checking);
    }

    private IEnumerator DownloadPracticePack()
    {
        if (!guestPractice || downloadingPracticePack) yield break;
        downloadingPracticePack = true;
        var generation = practiceGeneration;
        downloadPracticePack.interactable = false;
        SetStatus("正在下载公开题包…");
        yield return Send("/api/practice-pack?schemaVersion=2", null, "GET", null, json =>
        {
            if (!guestPractice || generation != practiceGeneration) return;
            var pack = ParsePracticePack(json);
            if (pack == null)
            {
                SetStatus("题包校验失败，已保留原有练习题。");
                return;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(practicePackPath));
                var temporary = practicePackPath + ".tmp";
                File.WriteAllText(temporary, json);
                if (File.Exists(practicePackPath)) File.Replace(temporary, practicePackPath, null);
                else File.Move(temporary, practicePackPath);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                SetStatus("题包保存失败，已保留原有练习题。");
                return;
            }
            downloadedPracticeQuestions = pack.items;
            StartCoroutine(showingReviewBook ? LoadReviewBook() : LoadPractice());
            SetStatus($"已更新题包，共 {pack.items.Length} 道下载题。");
        }, _ =>
        {
            if (guestPractice && generation == practiceGeneration)
                SetStatus("题包下载失败，仍可使用本机练习题。");
        }, showError: false);
        downloadingPracticePack = false;
        downloadPracticePack.interactable = true;
    }

    private void ShowPracticeRetry()
    {
        practicePhase = PracticePhase.RetryRequest;
        practiceNotice = "作答已保存在本机，联网后自动同步。";
        RenderPractice();
    }

    private void RetryPractice()
    {
        if (activeClassPack != null && !CheckClassPackExpiry()) return;
        if (practicePhase == PracticePhase.History)
            StartCoroutine(DownloadClassPack());
        else if (practicePhase == PracticePhase.ReviewBook)
            StartReviewGroup(true);
        else if (practicePhase == PracticePhase.Incorrect)
            SelectPracticeAnswer();
        else if (practicePhase == PracticePhase.Finished)
        {
            var missed = practiceGroup.Where(item => item.firstCorrect.HasValue && !item.correct).Select(item => item.question).ToArray();
            if (missed.Length > 0) StartPracticeGroup(missed);
        }
    }

    private void AdvancePractice()
    {
        if (activeClassPack != null && !CheckClassPackExpiry()) return;
        if (practicePhase == PracticePhase.History)
        {
            if (practiceHistory?.nextBeforeId > 0) StartCoroutine(LoadPracticeHistory(practiceHistory.nextBeforeId));
            return;
        }
        if (practicePhase == PracticePhase.ReviewBook)
        {
            StartReviewGroup(false);
            return;
        }
        if (practicePhase == PracticePhase.Finished)
        {
            if (showingReviewBook) StartCoroutine(LoadReviewBook());
            else StartNextPracticeGroup();
            return;
        }
        if (practicePhase is not (PracticePhase.Correct or PracticePhase.Incorrect or PracticePhase.RetryRequest)) return;
        if (practiceIndex + 1 < practiceGroup.Length)
        {
            practiceIndex++;
            practiceTextAnswer.SetTextWithoutNotify("");
            SelectPracticeAnswer();
            return;
        }

        practicePhase = PracticePhase.Finished;
        practiceSelection = 0;
        practiceNotice = "";
        RenderPractice();
    }

    private void StartReviewGroup(bool corrected)
    {
        var questions = reviewBook.Where(question => question.corrected == corrected).Take(PracticeGroupSize).ToArray();
        if (questions.Length > 0) StartPracticeGroup(questions);
    }

    private void RenderPractice()
    {
        var view = uiRoot.View.practice;
        downloadPracticePack.gameObject.SetActive(true);
        downloadPracticePack.GetComponentInChildren<Text>().text = guestPractice ? "下载题包" : "练习历史";
        UpdatePracticeDownloadButton();
        view.home.GetComponentInChildren<UnityEngine.UI.Text>().text = guestPractice ? "返回登录" : "返回首页";
        var finished = practicePhase == PracticePhase.Finished;
        var book = practicePhase == PracticePhase.ReviewBook;
        var history = practicePhase == PracticePhase.History;
        var retrySync = practicePhase == PracticePhase.RetryRequest;
        var showingQuestion = practicePhase is not (PracticePhase.Loading or PracticePhase.Unavailable) && !finished && !book && !history;
        var canSelect = practicePhase == PracticePhase.Selecting;
        var answered = practicePhase == PracticePhase.Correct || practicePhase == PracticePhase.Incorrect;
        var question = showingQuestion ? practiceGroup[practiceIndex].question : null;
        var textQuestion = IsTextPractice(question);
        var filters = !guestPractice && activeClassPack == null && !showingReviewBook && !showingPracticeHistory &&
            (canSelect || finished || practicePhase == PracticePhase.Unavailable);
        topicFilter.gameObject.SetActive(filters);
        difficultyFilter.gameObject.SetActive(filters);
        favoriteFilter.gameObject.SetActive(filters);
        toggleFavorite.gameObject.SetActive(filters && canSelect && question != null);
        var topicLabel = practiceTopic?.Length > 6 ? practiceTopic.Substring(0, 6) + "…" : practiceTopic;
        topicFilter.GetComponentInChildren<Text>(true).text = string.IsNullOrEmpty(topicLabel) ? "全部知识点" : topicLabel;
        difficultyFilter.GetComponentInChildren<Text>(true).text = DifficultyLabels[practiceDifficulty];
        favoriteFilter.GetComponentInChildren<Text>(true).text = favoritesOnly ? "仅收藏" : "全部题目";
        toggleFavorite.GetComponentInChildren<Text>(true).text = question?.favorite == true ? "取消收藏" : "收藏";
        toggleFavorite.interactable = !favoriteSaving;
        practiceTextAnswer.gameObject.SetActive(textQuestion && !answered);
        practiceTextAnswer.interactable = canSelect;
        if (textQuestion)
        {
            var program = question.questionType == ProgramQuestion;
            practiceTextAnswer.lineType = program ? InputField.LineType.MultiLineNewline : InputField.LineType.SingleLine;
            practiceTextAnswer.characterLimit = program ? 16384 : 500;
            practiceTextAnswer.textComponent.supportRichText = false;
            ApplyFontSize(practiceTextAnswer.textComponent, ReadFontSize(program ? CodeFontKey : BodyFontKey));
            if (practiceTextAnswer.placeholder is Text placeholder) placeholder.text = program ? "输入 C 源代码" : "输入填空答案";
        }
        view.progress.text = showingQuestion ? $"第 {practiceIndex + 1} / {practiceGroup.Length} 题" : "";
        if (!guestPractice && pendingPractice.Count > 0)
            view.progress.text += $"{(showingQuestion ? " · " : "")}待同步 {pendingPractice.Count}";
        view.feedback.text = practiceNotice;
        view.feedback.color = practicePhase == PracticePhase.Correct ? new Color(.10f, .47f, .28f) : UiTheme.TextPrimary;
        view.feedback.gameObject.SetActive(showingQuestion && !string.IsNullOrEmpty(practiceNotice));
        view.stem.text = history ? (practiceHistory?.items?.Length > 0 ? "练习历史" : "暂无练习历史")
            : showingQuestion ? (textQuestion ? "【" + QuestionTypeName(question.questionType) + "】" : "") + question.stem
            : finished ? DescribePracticeResult() : book
                ? $"待复练 {reviewBook.Count(q => !q.corrected)} 题 · 已订正 {reviewBook.Count(q => q.corrected)} 题"
                : practiceNotice;
        if (book && guestPractice)
        {
            var record = LoadGuestRecord();
            view.stem.text += $"\n本机累计作答 {record.answered} 次 · 答对 {record.correct} 次";
        }
        view.review.interactable = practicePhase != PracticePhase.Loading && practicePhase != PracticePhase.Checking;
        view.reviewLabel.text = showingReviewBook || showingPracticeHistory ? "普通练习" : "错题本";
        var details = history ? string.Join("\n\n", (practiceHistory?.items ?? Array.Empty<PracticeHistoryEntry>()).Select(DescribePracticeHistory))
            : book ? string.Join("\n\n", reviewBook.Select(q => $"[{(q.corrected ? "已订正" : "待复练")}] {q.stem}"))
            : answered ? practiceExplanation : "";
        if ((history || finished) && !guestPractice && !string.IsNullOrEmpty(practiceSyncNotice))
            details = practiceSyncNotice + "\n\n" + details;
        view.detailsScroll.gameObject.SetActive(!string.IsNullOrEmpty(details));
        view.details.text = details;
        view.detailsScroll.verticalNormalizedPosition = 1;
        var labels = question == null ? null : new[] { question.optionA, question.optionB, question.optionC, question.optionD };
        for (var i = 0; i < view.options.Length; i++)
        {
            var button = view.options[i];
            var selected = i + 1 == practiceSelection;
            button.gameObject.SetActive(showingQuestion && !answered && !retrySync && !textQuestion);
            button.interactable = canSelect;
            if (!showingQuestion) continue;
            view.optionLabels[i].text = $"{(char)('A' + i)}. {labels[i]}";
            var selectedColor = practicePhase == PracticePhase.Correct ? new Color(.76f, .93f, .80f) : new Color(.80f, .90f, 1f);
            button.targetGraphic.color = selected ? selectedColor : Color.white;
        }

        var canLoad = practicePhase == PracticePhase.Unavailable;
        view.confirm.gameObject.SetActive(canSelect || canLoad || retrySync);
        view.confirm.interactable = canLoad || retrySync || (textQuestion ? !string.IsNullOrWhiteSpace(practiceTextAnswer.text) : practiceSelection != 0);
        view.confirmLabel.text = canLoad ? "重新加载" : retrySync ? "立即同步" : "确认答案";
        view.retry.gameObject.SetActive(history || practicePhase == PracticePhase.Incorrect || (finished && practiceGroup.Any(item => item.firstCorrect.HasValue && !item.correct)) ||
            (book && reviewBook.Any(question => question.corrected)));
        view.retryLabel.text = history ? "班级题包" : book ? "复练已订正" : finished ? "复练错题" : "再试一次";
        view.next.gameObject.SetActive(answered || retrySync || finished || (book && reviewBook.Any(question => !question.corrected))
            || (history && practiceHistory?.nextBeforeId > 0));
        view.nextLabel.text = history ? "更早记录" : book ? "复练待复练" : finished ? (showingReviewBook ? "返回错题本" : "再练一组")
            : practiceIndex + 1 < practiceGroup.Length ? "下一题" : "查看结果";
    }

    private string DescribePracticeResult()
    {
        var firstCorrect = practiceGroup.Count(item => item.firstCorrect == true);
        var corrected = practiceGroup.Count(item => item.firstCorrect == false && item.correct);
        var missed = practiceGroup.Count(item => item.firstCorrect.HasValue && !item.correct);
        var pending = practiceGroup.Count(item => item.pendingId != null);
        var summary = $"本组练习完成\n首次答对 {firstCorrect} / {practiceGroup.Length} 题\n已订正 {corrected} 题 · 待复练 {missed} 题";
        return pending == 0 ? summary : $"{summary} · 待同步 {pending} 题";
    }

    private void LeavePractice()
    {
        guestPractice = false;
        activeClassPack = null;
        showingPracticeHistory = false;
        practiceHistory = null;
        practiceGeneration++;
        practicePool = Array.Empty<PracticeQuestion>();
        practiceCatalog = Array.Empty<PracticeQuestion>();
        practiceTopic = null;
        practiceDifficulty = 0;
        favoritesOnly = false;
        practiceGroup = Array.Empty<PracticeItem>();
        reviewBook = Array.Empty<PracticeQuestion>();
        practicePhase = PracticePhase.Unavailable;
        var feedback = uiRoot.View.practice.feedback.rectTransform;
        Tween.StopAll(onTarget: feedback);
        feedback.localScale = Vector3.one;
    }

    private void PlayPracticeFeedback()
    {
        var feedback = uiRoot.View.practice.feedback.rectTransform;
        Tween.StopAll(onTarget: feedback);
        feedback.localScale = Vector3.one;
        if (UiLayoutView.MotionEnabled)
            Tween.PunchScale(feedback, new Vector3(.06f, .06f, 0), duration: .18f, frequency: 8, useUnscaledTime: true);
        if (!FeedbackSoundEnabled) return;
        if (practiceSuccessClip == null) practiceSuccessClip = CreateFeedbackTone("练习答对", 560, 820, .13f);
        PlayFeedbackTone(practiceSuccessClip);
    }

    [Serializable] private sealed class PracticeQuestion
    {
        public long id;
        public string stem, optionA, optionB, optionC, optionD, explanation, revision, questionType, topic;
        public int correctOption, difficulty;
        public bool corrected, favorite;
        [NonSerialized] public bool downloaded;

        public PracticeQuestion ForReview(bool isCorrected)
        {
            var copy = (PracticeQuestion)MemberwiseClone();
            copy.corrected = isCorrected;
            return copy;
        }
    }
    [Serializable] private sealed class PracticePack
    {
        public long userId, classId, expiresAtUnix;
        public int schemaVersion, sizeBytes;
        public string packId, version, contentHash, payload;
        public PracticeQuestion[] items;
    }
    [Serializable] private sealed class GuestRecord { public int answered, correct; public GuestCorrection[] corrections; }
    [Serializable] private sealed class GuestCorrection { public string key; public bool corrected; }
    [Serializable] private sealed class PracticeEnvelope { public PracticeQuestion[] items; }
    [Serializable] private sealed class PracticeAnswer
    {
        public long questionId;
        public bool isCorrect;
        public int correctOption;
        public string explanation, judgeStatus, questionType;
        public string[] acceptedAnswers;
        public CaseResultDto[] testResults;
    }
    [Serializable] private sealed class FavoriteRequest { public bool favorite; }
    private sealed class PracticeItem { public PracticeQuestion question; public bool? firstCorrect; public bool correct; public string pendingId; }
}
