using System;
using System.Text;

namespace MusicPlayer
{
    // 文本编码猜测与乱码修复：
    // ID3v2 里大量存在「声明 Latin-1 / UTF-8 但实际是 GBK、Big5、Shift-JIS」的标签，
    // 也有「UTF-8 被当成 Latin-1 读」的乱码，这里统一做猜测与还原。
    // v2.0.1：补齐泰/西里尔/阿拉伯/希伯来/越南语代码页与对应打分正项；Big5 与 GBK 同分时
    // 用「特征字命中数」裁决；.lrc 与标签共用同一条判定链。
    // v2.0.1 修订：单字节族除「字母密度 + 剖面命中」外，各自再加一道证明——西里尔看元音占比
    // （俄文 42~43%，希伯来字母映射过来的假西里尔约 20%）、希伯来看词尾形正字法；
    // 与 CJK 的仲裁改用同一把尺（带特征字加权的 Score）并统一取 1.5 倍门槛；
    // 拉丁字母被双字节解码吃掉时判 CJK 不可信，回落到 Latin-1（不产出假汉字）。
    public static class TextDecode
    {
        static Encoding gbk, big5, sjis, euckr, thai, cyr, arab, hebr, viet;
        static bool ready;
        static readonly object gate = new object();

        static void Init()
        {
            if (ready) return;
            lock (gate)
            {
                if (ready) return;
                gbk = Safe(936);
                big5 = Safe(950);
                sjis = Safe(932);
                euckr = Safe(949);
                // 非 CJK 单字节语种（本机缺代码页时 Safe 返回 null，Guess 里全部跳过）
                thai = Safe(874);      // ISO-8859-11 / Windows-874 泰文
                cyr = Safe(1251);      // Windows-1251 西里尔（俄/乌/保）
                arab = Safe(1256);     // Windows-1256 阿拉伯
                hebr = Safe(1255);     // Windows-1255 希伯来
                viet = Safe(1258);     // Windows-1258 越南
                ready = true;
            }
        }

        static Encoding Safe(int cp)
        {
            try { return Encoding.GetEncoding(cp); } catch { return null; }
        }

        // 严格版：任何「落单字节/非法尾字节」都抛异常，用于乱码自愈——宽松解码会静默丢字节，
        // 那样任何 Latin-1 文本都能被"解释"成汉字，门槛就形同虚设。
        static Encoding SafeStrict(int cp)
        {
            try { return Encoding.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
            catch { return null; }
        }

        static bool AllAscii(byte[] d, int start, int len)
        {
            for (int i = 0; i < len; i++)
                if (d[start + i] >= 0x80) return false;
            return true;
        }

        static string Decode(Encoding e, byte[] d, int start, int len)
        {
            if (e == null) return null;
            try { return e.GetString(d, start, len); } catch { return null; }
        }

        // ---------------- 特征字表（打分加权项 / 同分裁决项） ----------------
        // 简繁异形字：取自「简化字总表」与常用字简繁对照（如 这/這、时/時、国/國、说/說）。
        // 只收两边字形确实不同的字，这样「谁解出来的才是这篇文章的字」可直接由命中数体现。
        static readonly char[] SIG_SIMP = new char[] {
            '\u8FD9','\u4E2A','\u4EEC','\u65F6','\u8BF4','\u4E3A','\u56FD','\u5B66','\u4F1A','\u5BF9','\u5C31','\u5E94','\u8BE5','\u5F00','\u5173','\u8F66','\u95E8','\u95EE','\u95F4','\u89C1','\u73B0','\u5B9E','\u70B9','\u957F','\u5F20','\u7ECF','\u7ED9','\u8BA4','\u8BA9','\u6837','\u8BED','\u8BFB','\u542C','\u7231','\u604B','\u68A6','\u8BB0','\u5FC6','\u8FDC','\u8FB9','\u8FC7','\u8FD0','\u91CC','\u6C14','\u98CE','\u98DE','\u4E91','\u5934','\u56E2','\u5706','\u4E3D','\u6B22','\u4E50','\u58F0','\u8C03','\u8BCD','\u5355','\u89C9','\u5F97'
        };
        static readonly char[] SIG_TRAD = new char[] {
            '\u9019','\u500B','\u5011','\u6642','\u8AAA','\u70BA','\u570B','\u5B78','\u6703','\u5C0D','\u5C31','\u61C9','\u8A72','\u958B','\u95DC','\u8ECA','\u9580','\u554F','\u9593','\u898B','\u73FE','\u5BE6','\u9EDE','\u9577','\u5F35','\u7D93','\u7D66','\u8A8D','\u8B93','\u6A23','\u8A9E','\u8B80','\u807D','\u611B','\u6200','\u5922','\u8A18','\u61B6','\u9060','\u908A','\u904E','\u904B','\u88E1','\u6C23','\u98A8','\u98DB','\u96F2','\u982D','\u5718','\u5713','\u9E97','\u6B61','\u6A02','\u8072','\u8ABF','\u8A5E','\u55AE','\u89BA'
        };
        // 日语最常用的假名（助词、断定/过去助动词、常见词尾）：用来把 Shift-JIS 从 GBK 的假汉字里救出来。
        static readonly char[] SIG_KANA = new char[] {
            '\u306E','\u306B','\u306F','\u3092','\u305F','\u3066','\u3068','\u3067','\u304C','\u3057','\u3059','\u304B','\u306A','\u308B','\u3044','\u3063','\u3042','\u3053','\u307E','\u305D','\u3060','\u308C','\u3082','\u3046','\u304F','\u304D','\u3093'
        };
        // 韩语最常用的助词/词尾/-하다 语干（韩文按音节表意，命中即语言证明）。
        static readonly char[] SIG_HANGUL = new char[] {
            '\uC774','\uB2E4','\uB294','\uC5D0','\uC11C','\uB97C','\uC5B4','\uACE0','\uD558','\uB3C4','\uB85C','\uB098','\uC9C0','\uB2C8','\uC2DC','\uC694','\uB9AC','\uC790','\uB9CC','\uC218','\uC788','\uC5C6','\uAC8C','\uB370'
        };
        // 各单字节语种的高频字母（按该语言字母频率序：泰文按常用辅音/元音、俄文按 оеаинтсрвл…）。
        // 只用于「语言证明」：命中率够高才认这个编码，够不上就当没识别出来（保持现状，不会更差）。
        static readonly char[] SIG_THAI = new char[] {
            '\u0E32','\u0E01','\u0E23','\u0E2D','\u0E40','\u0E19','\u0E22','\u0E21','\u0E2A','\u0E15','\u0E25','\u0E27','\u0E2B','\u0E17','\u0E1B','\u0E02','\u0E08','\u0E0A','\u0E14','\u0E1E','\u0E07','\u0E04','\u0E44','\u0E41','\u0E33','\u0E30','\u0E34','\u0E31','\u0E35','\u0E37','\u0E38','\u0E39','\u0E48','\u0E49','\u0E47','\u0E4C'
        };
        static readonly char[] SIG_CYR = new char[] {   // 小写形式，查表时统一按小写比较
            '\u043E','\u0435','\u0430','\u0438','\u043D','\u0442','\u0441','\u0440','\u0432','\u043B','\u043A','\u043C','\u0434','\u043F','\u0443','\u044F','\u044B','\u044C','\u0433','\u0437','\u0431','\u0447','\u0439','\u0445','\u0436','\u0448','\u044E','\u0446','\u0449','\u0444','\u044D','\u044A','\u0451'
        };
        static readonly char[] SIG_ARAB = new char[] {
            '\u0627','\u0644','\u0645','\u0648','\u0646','\u0631','\u0628','\u064A','\u062A','\u0639','\u0647','\u0633','\u062F','\u062D','\u0642','\u0643','\u062C','\u0641','\u0634','\u0635','\u0637','\u0621','\u0623','\u0629','\u0626','\u0625','\u0622','\u0649'
        };
        // 希伯来 27 个字母按真实词频排序（词尾形 ם/ן/ך/ף/ץ 是普通字母、约占全部字母的 1/4，
        // 因此按频率插进表里，而不是全部堆到表尾——否则「取表头 N 项」的命中率对希伯来系统性偏低）。
        static readonly char[] SIG_HEBR = new char[] {
            '\u05D9','\u05D5','\u05D4','\u05DC','\u05D0','\u05DE','\u05E8','\u05D1','\u05EA','\u05DD','\u05E0','\u05E9','\u05DB','\u05E2','\u05DF','\u05D3','\u05D7','\u05E7','\u05E4','\u05E1','\u05D2','\u05D8','\u05D6','\u05E6','\u05DA','\u05E3','\u05E5'
        };
        // 俄语元音（а е ё и о у ы э ю я）：俄语语料里元音字母占全部字母的 42~43%；
        // 而「希伯来字母经 cp1251 映射」出来的假西里尔只有 א→а、ו→е、ט→и、מ→о、ף→у 五个元音像
        // （这些字母在希伯来语里合计约 20%），所以元音占比能把真俄文与希伯来伪装分开。
        static readonly char[] VOWEL_CYR = new char[] {
            '\u0430','\u0435','\u0451','\u0438','\u043E','\u0443','\u044B','\u044D','\u044E','\u044F'
        };
        // 希伯来词尾形（ם ן ך ף ץ）：硬正字法——词尾形只能出现在词末，出现在词首或词中即非法。
        // 俄文字母经 cp1255 映射后，词尾形必然出现在词首/词中（如 "מם םו"），据此否决。
        static readonly char[] HEBR_FINAL = new char[] { '\u05DD','\u05DF','\u05DA','\u05E3','\u05E5' };
        static readonly char[] SIG_VIET = new char[] {
            '\u00E0','\u00E1','\u1EA3','\u00E3','\u1EA1','\u0103','\u00E2','\u0111','\u00EA','\u00F4','\u01A1','\u01B0','\u1EA7','\u1EB1','\u1EAD','\u1EB9','\u1EC7','\u1EC3','\u1EC1','\u1EBF','\u1ED3','\u1ED5','\u1ED7','\u1ED9','\u1EDD','\u1EDF','\u1EE1','\u1EE3','\u1EE5','\u1EE7','\u1EE9','\u1EEB','\u1EED','\u1EEF','\u1EF3','\u1EF9','\u1EF5'
        };

        static bool InTable(char[] t, char c)
        {
            for (int i = 0; i < t.Length; i++) if (t[i] == c) return true;
            return false;
        }

        /// <summary>字节串 -> 文本：先试 UTF-8，再按文字得分挑选 GBK / Big5 / Shift-JIS / EUC-KR，
        /// 都不像时再考虑泰/西里尔/阿拉伯/希伯来/越南的单字节代码页。</summary>
        public static string Guess(byte[] d, int start, int len)
        {
            if (d == null || len <= 0 || start < 0 || start + len > d.Length) return "";
            if (AllAscii(d, start, len)) return Encoding.GetEncoding(28591).GetString(d, start, len);
            Init();

            try { return new UTF8Encoding(false, true).GetString(d, start, len); }
            catch { }

            // 1) 多字节 CJK 家族。主序按 Score；同分时比特征字命中数，命中多者胜（差 >=3 才改判，
            //    避免随机命中把已经判对的简体 GBK 抢走），因此「同分恒判 GBK」不再成立。
            Encoding[] cjk = new Encoding[] { gbk, big5, sjis, euckr };
            string cjkText = null;
            int cjkScore = int.MinValue, cjkSig = 0;
            for (int i = 0; i < cjk.Length; i++)
            {
                string s = Decode(cjk[i], d, start, len);
                if (s == null) continue;
                int sc = Score(s);
                int sg = SigHits(s);
                if (sc > cjkScore || (sc == cjkScore && sg >= cjkSig + 3))
                {
                    cjkScore = sc; cjkSig = sg; cjkText = s;
                }
            }

            // 2) 单字节语种家族。每个候选只看「自己那套文字」：
            //    自身字母密度 >=0.7/字节、坏字符 <=5%、高频字母剖面命中率达标（语言证明）；
            //    希伯来另加一道词尾形正字法证明（挡西里尔/俄文伪装）。cp1251 与 cp1255 的字母区
            //    完全重叠，两者的分歧交给下面的 2b) 冲突区裁定，互不串台。
            Encoding[] sb = new Encoding[] { thai, cyr, arab, hebr, viet };
            char[][] prof = new char[][] { SIG_THAI, SIG_CYR, SIG_ARAB, SIG_HEBR, SIG_VIET };
            int[] topN = new int[] { 36, 12, 12, 12, 12 };     // 泰文音素集大，用整表
            int[] minCov = new int[] { 70, 55, 60, 65, 60 };   // 命中率阈值（百分数）
            string sbText = null, cyrText = null, hebrText = null;
            int sbBase = int.MinValue, sbCov = -1, cyrLetters = 0;
            for (int i = 0; i < sb.Length; i++)
            {
                string s = Decode(sb[i], d, start, len);
                if (s == null) continue;
                int letters = Letters(i, s);
                if (letters <= 0) continue;
                if (letters * 10 < len * 7) continue;                  // 自身字母 / 字节 < 0.7
                if (Junk(s) * 20 > s.Length) continue;                 // 坏字符 > 5%
                int cov = ProfileHits(s, prof[i], topN[i]) * 100 / letters;
                if (cov < minCov[i]) continue;                         // 语言证明不足
                if (i == 3 && !HebFinalOk(s)) continue;                // 正字法证明（挡西里尔伪装）
                if (i == 1) { cyrText = s; cyrLetters = letters; }
                if (i == 3) hebrText = s;
                // 剖面命中率高者优先；同率时比基础分；全同则保持先出现者（确定性）
                if (cov > sbCov || (cov == sbCov && ScoreBase(s) > sbBase))
                {
                    sbCov = cov; sbBase = ScoreBase(s); sbText = s;
                }
            }

            // 2b) 冲突区裁定：cp1251 的小写西里尔区 0xE0..0xFA 正是 cp1255 的希伯来字母区
            //     （א=0xE0 … ת=0xFA），两个假设在字节层面完全共线、各自都能通过密度/剖面闸门。
            //     这时只能用音系统计分开：俄文语料里元音字母占 42~43%，而「希伯来字母映射成的
            //     假西里尔」只有 א→а、ו→е、ט→и、מ→о、ף→у 五个元音像（约 21%）。
            //     门槛取两者中点 1/3 偏上，只在这两个假设同时成立时才用，不影响其他语种判定。
            if (cyrText != null && hebrText != null)
            {
                sbText = CyrVowelOk(cyrText, cyrLetters) ? cyrText : hebrText;
                sbBase = ScoreBase(sbText);
            }

            // 3) 仲裁：同一个字节串的两种解读，用同一把尺（带特征字加权的 Score）来比，
            //    不看「谁总分更高」而看「谁把同样的字节解释得更像真实语言」。
            //    实测：真实单字节文本压过 CJK 解读 2.1~3.1 倍；被误读成汉字的单字节文本只有 1.0~1.4 倍。
            //    1.5 倍正落在两簇之间。旧版按语种给 2.0 倍（泰文）在数学上不可达：泰文字符单字节
            //    最多 2 分/字节，GBK 汉字 3 分/2 字节 = 1.5 分/字节，比值上限只有 1.33。
            //    CJK 解码被污染（>=3% 坏字符）时门槛降到 1.15 倍。
            bool cjkTrusted = (cjkText != null && cjkScore > 0 && !AsciiShredded(d, start, len, cjkText));
            if (sbText != null && (!cjkTrusted || sbBase <= 0)) return sbText;
            if (sbText != null && cjkTrusted)
            {
                int cjkSc = Score(cjkText);
                int need = (Junk(cjkText) * 100 >= cjkText.Length * 3) ? 115 : 150;
                if (cjkSc <= 0 || Score(sbText) * 100 >= cjkSc * need) return sbText;
            }

            if (cjkTrusted) return cjkText;
            return Encoding.GetEncoding(28591).GetString(d, start, len);
        }

        /// <summary>只在 GBK(cp936) 与 Big5(cp950) 之间择优：ID3v1 的 30 字节字段本身就是这两种
        /// 原生双字节码，全量 Guess 里的 Shift-JIS / EUC-KR / 西里尔等候选只会把它抢走
        /// （'林俊杰' 被解成韩文 '주에쌤'、'信乐团' 被解成西里尔 'РЕАЦНЕ'）。
        /// 同分决胜：GBK 没有假名与谚文区，若 GBK 的解里出现假名/谚文即说明字节实为 Big5，改判 Big5；
        /// 否则同分判 GBK（'梁靜茹' '刘德华' 等大量实测同分样本都是 GBK 对）。
        /// 两个候选都拿不到分（或代码页缺失/解码异常）才回落全量 Guess，绝不回落 Latin-1。</summary>
        public static string GuessCjk(byte[] d, int start, int len)
        {
            if (d == null || len <= 0 || start < 0 || start + len > d.Length) return "";
            Init();
            string a = Decode(gbk, d, start, len);      // cp936
            string b = Decode(big5, d, start, len);     // cp950
            int sa = a == null ? int.MinValue : Score(a);
            int sb = b == null ? int.MinValue : Score(b);
            if (sa <= 0 && sb <= 0) return Guess(d, start, len);
            if (sa != sb) return sa > sb ? a : b;
            return HasKanaOrHangul(a) ? b : a;
        }

        static bool HasKanaOrHangul(string s)
        {
            if (s == null) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF)) return true;
            }
            return false;
        }

        /// <summary>西里尔假设的音系证明（只用于 cp1251/cp1255 冲突区）：俄语元音字母占全部西里尔字母
        /// 33% 以上（真实俄文 42~43%，希伯来伪装约 21%）。字母少于 6 个时不做否决——样本太短，
        /// 统计无意义，此时保持"先出现者（西里尔）胜"的既有行为。</summary>
        static bool CyrVowelOk(string s, int letters)
        {
            if (letters < 6) return true;
            int v = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char lo = char.ToLowerInvariant(s[i]);
                if (InTable(VOWEL_CYR, lo)) v++;
            }
            return v * 100 >= letters * 33;
        }

        /// <summary>希伯来假设的正字法证明：词尾形（ם ן ך ף ץ）后面不得再跟希伯来字母
        /// （中间可以有元音点/重音）。真实希伯来文恒满足；俄文字母映射过来的"希伯来文"必违反。</summary>
        static bool HebFinalOk(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (!InTable(HEBR_FINAL, s[i])) continue;
                for (int k = i + 1; k < s.Length; k++)
                {
                    char c = s[k];
                    if (c >= 0x0591 && c <= 0x05C7) continue;      // 元音点/重音，跳过看下一个
                    if (c >= 0x05D0 && c <= 0x05EA) return false;  // 词尾形后面又来字母 => 非法
                    break;
                }
            }
            return true;
        }

        /// <summary>CJK 假设证伪：双字节解码把拉丁字母当尾部字节吃掉。
        /// 实测真实 CJK 行的非 ASCII 字节占比 76%~100%，而"拉丁字母 + 少量重音"的单字节文本只有
        /// 10%~30%；因此只在「输入以 ASCII 为主（高位字节 <60%）且解码后丢了 >=2 个 ASCII 字母」
        /// 时判 CJK 不可信 —— 这也正是越南文 cp1258 被误读成汉字的情形。</summary>
        static bool AsciiShredded(byte[] d, int start, int len, string cjk)
        {
            int hi = 0, inLetters = 0;
            for (int i = 0; i < len; i++)
            {
                byte b = d[start + i];
                if (b >= 0x80) hi++;
                else if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z')) inLetters++;
            }
            if (hi * 100 >= len * 60) return false;
            int outLetters = 0;
            for (int i = 0; i < cjk.Length; i++)
            {
                char c = cjk[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) outLetters++;
            }
            return inLetters - outLetters >= 2;
        }

        /// <summary>候选 i 的「自身字母」数：泰=0 西里尔=1 阿拉伯=2 希伯来=3 越南=4。</summary>
        static int Letters(int idx, string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (idx == 0) { if (c >= 0x0E01 && c <= 0x0E5B) n++; }
                else if (idx == 1) { if ((c >= 0x0410 && c <= 0x044F) || c == 0x0401 || c == 0x0451) n++; }
                else if (idx == 2)
                {
                    if ((c >= 0x0620 && c <= 0x064A) || (c >= 0x0660 && c <= 0x06FF) || (c >= 0x0750 && c <= 0x077F)) n++;
                }
                else if (idx == 3) { if (c >= 0x05D0 && c <= 0x05EA) n++; }
                else
                {
                    char lo = char.ToLowerInvariant(c);
                    if ((c >= 0x1EA0 && c <= 0x1EFF) || (c >= 0x0100 && c <= 0x017F)
                        || ((c >= 0xA0 && c <= 0xFF) && InTable(SIG_VIET, lo))) n++;
                }
            }
            return n;
        }

        /// <summary>高频字母剖面命中数：只看该语言表的前 topN 项（这些表本身按字母频率序排，前几项即最高频字母）。</summary>
        static int ProfileHits(string s, char[] table, int topN)
        {
            if (topN > table.Length) topN = table.Length;
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char lo = char.ToLowerInvariant(s[i]);
                for (int k = 0; k < topN; k++)
                    if (table[k] == lo) { n++; break; }
            }
            return n;
        }

        /// <summary>坏字符数：替换符、控制符、私用区、以及跑错语种才会出现的 Latin-1 补充区字符。</summary>
        static int Junk(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\uFFFD' || (c < 0x20 && c != '\t' && c != '\r' && c != '\n')) { n++; continue; }
                if (c >= 0xE000 && c <= 0xF8FF) { n++; continue; }
                if ((c >= 0xA0 && c <= 0xFF) && !InTable(SIG_VIET, c)) n++;
            }
            return n;
        }

        /// <summary>特征字命中总数（所有语言表），用于同分裁决与语言证明。</summary>
        static int SigHits(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                char lo = char.ToLowerInvariant(c);
                if (InTable(SIG_SIMP, c) || InTable(SIG_TRAD, c) || InTable(SIG_KANA, c)
                    || InTable(SIG_HANGUL, c) || InTable(SIG_THAI, c) || InTable(SIG_CYR, lo)
                    || InTable(SIG_ARAB, c) || InTable(SIG_HEBR, c) || InTable(SIG_VIET, lo)) n++;
            }
            return n;
        }

        /// <summary>给一段文本打分：本语种文字越多越可信，替换符/控制符/私用区扣分。</summary>
        public static int Score(string s) { return Score(s, true); }

        /// <summary>不含特征字加权的同族对比分量（同一段文本的判定是确定的，无顺序/随机依赖）。</summary>
        static int ScoreBase(string s) { return Score(s, false); }

        static int Score(string s, bool sig)
        {
            if (string.IsNullOrEmpty(s)) return -1;
            int score = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                char lo = char.ToLowerInvariant(c);
                if (c == '\uFFFD') { score -= 30; continue; }
                if (c < 0x20 && c != '\t' && c != '\r' && c != '\n') { score -= 30; continue; }
                if (c >= 0x4E00 && c <= 0x9FFF)                       // 汉字
                    score += 3 + ((sig && (InTable(SIG_SIMP, c) || InTable(SIG_TRAD, c))) ? 2 : 0);
                else if (c >= 0x3040 && c <= 0x30FF)                  // 假名
                    score += 3 + ((sig && InTable(SIG_KANA, c)) ? 2 : 0);
                else if (c >= 0xAC00 && c <= 0xD7AF)                  // 谚文
                    score += 3 + ((sig && InTable(SIG_HANGUL, c)) ? 2 : 0);
                else if (c >= 0x3000 && c <= 0x303F) score += 1;      // CJK 标点
                else if (c < 0x80) score += 1;                        // ASCII
                else if (c >= 0x0E00 && c <= 0x0E7F)                  // 泰文
                    score += 2 + ((sig && InTable(SIG_THAI, c)) ? 2 : 0);
                else if (c >= 0x0400 && c <= 0x04FF)                  // 西里尔
                    score += 2 + ((sig && InTable(SIG_CYR, lo)) ? 2 : 0);
                else if ((c >= 0x0600 && c <= 0x06FF) || (c >= 0x0750 && c <= 0x077F)
                    || (c >= 0xFB50 && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF))   // 阿拉伯
                    score += 2 + ((sig && InTable(SIG_ARAB, c)) ? 2 : 0);
                else if (c >= 0x0590 && c <= 0x05FF)                  // 希伯来
                    score += 2 + ((sig && InTable(SIG_HEBR, c)) ? 2 : 0);
                else if (c >= 0x1EA0 && c <= 0x1EFF)                  // 拉丁扩展附加区（越南文专用区）
                    score += 2 + ((sig && InTable(SIG_VIET, lo)) ? 2 : 0);
                else if (c >= 0x0100 && c <= 0x017F)                  // 拉丁扩展 A（ă/đ/ơ/ư 等）
                    score += 1 + ((sig && InTable(SIG_VIET, lo)) ? 1 : 0);
                else if (c >= 0x0300 && c <= 0x036F) score += 1;      // 组合附加符号（越南文声调）
                else if (c >= 0xA0 && c <= 0xFF)                      // Latin-1 补充区
                {
                    // 越南文的 à/á/â/ê/ô/ơ/ư 走正项，其余 Latin-1 补充区仍是「多半误判」的扣分项
                    if (InTable(SIG_VIET, lo)) { if (sig) score += 2; }
                    else score -= 2;
                }
                else if (c >= 0xE000 && c <= 0xF8FF) score -= 5;      // 私用区
                // 其余区段仍为 0：既不加分也不扣分
            }
            return score;
        }

        /// <summary>修复「UTF-8 字节被当作 Latin-1 / GBK 解码」造成的乱码；对「GBK/Big5 字节被当作
        /// Latin-1 解码」的老乱码再走一次受限的 ReviveCjk 自愈。</summary>
        public static string Fix(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            int high = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 0x80 && c <= 0xFF) { high++; continue; }
                if (c >= 0x100) return s;      // 已经是正常的多字节文字，不需要修复
            }
            if (high < 2) return s;            // 纯 ASCII 或只有一个重音字符：不介入
            byte[] raw = new byte[s.Length];
            for (int i = 0; i < s.Length; i++) raw[i] = (byte)s[i];   // 上面已保证全 <=0xFF
            try
            {
                // 把每个字符当作一个字节还原，再按 UTF-8 严格解码
                string fixedText = new UTF8Encoding(false, true).GetString(raw);
                if (ScoreBase(fixedText) > ScoreBase(s) + 2) return fixedText;
            }
            catch { }
            return ReviveCjk(s, raw);
        }

        // 乱码自愈（辅修）：老版本按 Latin-1 硬解 ID3v1，把 GBK/Big5 字节存成了 "ÁÖ¿¡½Ü" 这类串。
        // 门槛刻意收得很紧——宁可漏修，也不许把本来正常的 Latin-1 文本（café / naïve / Grüße）改坏：
        //   1) 高位字节(>=0x80) >=2 个，且占全串 >=60%（真实 Latin-1 词的高位占比远低于此）；
        //   2) cp936 / cp950 必须「严格」解码成功（落单字节即抛异常→否决，如 0xD6 落单）；
        //   3) 解出的汉字 >=2 个，且占非空白字符 >=60%（"Grüße" 只解出 1 个汉字，必被否）；
        //   4) Score 比现状高 >=4 分。四条全过才采纳，否则原样返回。
        static string ReviveCjk(string s, byte[] raw)
        {
            int high = 0;
            for (int i = 0; i < s.Length; i++) if (s[i] >= 0x80) high++;
            if (high < 2 || high * 10 < s.Length * 6) return s;
            Encoding[] cand = new Encoding[] { SafeStrict(936), SafeStrict(950) };
            string best = null;
            int bestScore = int.MinValue;
            for (int i = 0; i < cand.Length; i++)
            {
                string t = Decode(cand[i], raw, 0, raw.Length);
                if (t == null) continue;
                int han = 0, ns = 0;
                for (int k = 0; k < t.Length; k++)
                {
                    char c = t[k];
                    if (char.IsWhiteSpace(c)) continue;
                    ns++;
                    if (c >= 0x4E00 && c <= 0x9FFF) han++;
                }
                if (han < 2 || han * 10 < ns * 6) continue;
                int sc = Score(t);
                if (sc > bestScore) { bestScore = sc; best = t; }
            }
            if (best == null) return s;
            return bestScore >= Score(s) + 4 ? best : s;
        }

        /// <summary>整理空白与控制字符（不改变文字内容）。</summary>
        public static string Tidy(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\0') continue;
                bool isSpace = (c == ' ' || c == '\t' || c == '\u3000' || c == '\u00A0' || char.IsControl(c));
                if (isSpace)
                {
                    if (!space && sb.Length > 0) sb.Append(' ');
                    space = true;
                    continue;
                }
                space = false;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}
