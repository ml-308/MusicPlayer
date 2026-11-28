using System;
using System.Text;

namespace MusicPlayer
{
    // 文本编码猜测与乱码修复：
    // ID3v2 里大量存在「声明 Latin-1 / UTF-8 但实际是 GBK、Big5、Shift-JIS」的标签，
    // 也有「UTF-8 被当成 Latin-1 读」的乱码，这里统一做猜测与还原。
    public static class TextDecode
    {
        static Encoding gbk, big5, sjis, euckr;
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
                ready = true;
            }
        }

        static Encoding Safe(int cp)
        {
            try { return Encoding.GetEncoding(cp); } catch { return null; }
        }

        static bool AllAscii(byte[] d, int start, int len)
        {
            for (int i = 0; i < len; i++)
                if (d[start + i] >= 0x80) return false;
            return true;
        }

        /// <summary>字节串 -> 文本：先试 UTF-8，再按文字得分挑选 GBK / Big5 / Shift-JIS / EUC-KR。</summary>
        public static string Guess(byte[] d, int start, int len)
        {
            if (d == null || len <= 0 || start < 0 || start + len > d.Length) return "";
            if (AllAscii(d, start, len)) return Encoding.GetEncoding(28591).GetString(d, start, len);
            Init();

            try { return new UTF8Encoding(false, true).GetString(d, start, len); }
            catch { }

            string best = null;
            int bestScore = int.MinValue;
            Encoding[] cands = new Encoding[] { gbk, big5, sjis, euckr };
            for (int i = 0; i < cands.Length; i++)
            {
                if (cands[i] == null) continue;
                string s;
                try { s = cands[i].GetString(d, start, len); }
                catch { continue; }
                int score = Score(s);
                // 同分时优先 GBK（中文标签最常见）
                if (score > bestScore) { bestScore = score; best = s; }
            }
            if (best != null && bestScore > 0) return best;
            return Encoding.GetEncoding(28591).GetString(d, start, len);
        }

        /// <summary>给一段文本打分：中日韩字符越多越可信，替换符/控制符扣分。</summary>
        public static int Score(string s)
        {
            if (string.IsNullOrEmpty(s)) return -1;
            int score = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\uFFFD') { score -= 30; continue; }
                if (c < 0x20 && c != '\t') { score -= 30; continue; }
                if (c >= 0x4E00 && c <= 0x9FFF) score += 3;          // 汉字
                else if (c >= 0x3040 && c <= 0x30FF) score += 3;     // 假名
                else if (c >= 0xAC00 && c <= 0xD7AF) score += 3;     // 谚文
                else if (c >= 0x3000 && c <= 0x303F) score += 1;     // CJK 标点
                else if (c < 0x80) score += 1;                       // ASCII
                else if (c >= 0xA0 && c <= 0xFF) score -= 2;         // Latin-1 补充区（多半是误判）
                else if (c >= 0xE000 && c <= 0xF8FF) score -= 5;     // 私用区
                else score += 0;
            }
            return score;
        }

        /// <summary>修复「UTF-8 字节被当作 Latin-1 / GBK 解码」造成的乱码。</summary>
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
            if (high < 2) return s;
            try
            {
                // 把每个字符当作一个字节还原，再按 UTF-8 严格解码
                byte[] raw = new byte[s.Length];
                for (int i = 0; i < s.Length; i++)
                {
                    if (s[i] > 0xFF) return s;
                    raw[i] = (byte)s[i];
                }
                string fixedText = new UTF8Encoding(false, true).GetString(raw);
                if (Score(fixedText) > Score(s) + 2) return fixedText;
            }
            catch { }
            return s;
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
