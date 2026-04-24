using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace fsm.Utils
{
    public static class StringSafe
    {
        // {0}, {1:N2} gibi delikleri yakalar (kaçırılmış {{ }} hariç)
        private static readonly Regex CompositeHole =
            new Regex(@"(?<!{){\d+[^}]*}(?!})", RegexOptions.Compiled);

        /// <summary>
        /// Dinamik metni güvenle formatlar.
        /// - args yoksa: format yapmadan aynen döndürür
        /// - args varsa ve biçim uygunsa: string.Format çalıştırır
        /// - FormatException olursa: literal metni döndürür
        /// </summary>
        public static string TryFormat(string format, params object[] args)
        {
            if (string.IsNullOrEmpty(format)) return format ?? string.Empty;

            // Argüman yoksa asla formatlama
            if (args == null || args.Length == 0) return format;

            // Argüman var ama delik yoksa: en güvenlisi tek argümanı yazdırmak
            if (!CompositeHole.IsMatch(format))
                return string.Format(CultureInfo.InvariantCulture, "{0}", args[0]);

            try
            {
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
            catch (FormatException)
            {
                return format; // güvenli düşüş
            }
        }

        /// <summary>
        /// Bir string’i $"..." veya string.Format içinde güvenle kullanmak için
        /// { ve } karakterlerini kaçırır.
        /// </summary>
        public static string EscapeBraces(string s)
            => s?.Replace("{", "{{").Replace("}", "}}");
    }
}
