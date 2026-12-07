using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;

namespace Puniemu.Src.Server.CustomAuth
{
    public static class AuthManager
    {
        // code -> (email, action, device, save and expiration)
        public static ConcurrentDictionary<
            int,
            (
                string email,
                bool isLink,
                string udkey,
                string gdkey,
                DateTime expires
            )> CodeCache = new();

        public static void CleanupExpiredCodes()
        {
            foreach (var entry in CodeCache)
            {
                if (DateTime.UtcNow > entry.Value.expires)
                {
                    CodeCache.TryRemove(entry.Key, out _);
                }
            }
        }

        public static async Task SendCodeEmail(string email, int code)
        {
            var myEmail = DataManager.Logic.DataManager
                .EmailForAuthMessages
                ?.Trim();
            var pass = string.Concat(
                (DataManager.Logic.DataManager.AppPasswordForAuthMessages ?? string.Empty)
                .Where(character => !char.IsWhiteSpace(character)));
            if (string.IsNullOrWhiteSpace(myEmail) ||
                string.IsNullOrWhiteSpace(pass))
            {
                throw new InvalidOperationException(
                    "The account-link email service is not configured.");
            }

            using var client = new SmtpClient("smtp.gmail.com")
            {
                Port = 587,
                EnableSsl = true,
                Timeout = 15000,
                Credentials = new NetworkCredential(
                    myEmail,
                    pass
                )
            };

            var mail = new MailMessage
            {
                From = new MailAddress(myEmail),
                Subject = "Your account managment code",
                Body = $"Your account managment code is: {code}\n\nTo continue this process, enter the code in the \"Confirm action\" menu in the game settings.\nThis code expires in 15 minutes.",
                IsBodyHtml = false
            };

            mail.To.Add(email);

            await client.SendMailAsync(mail);
        }

        public static bool TryNormalizeEmail(
            string rawEmail,
            out string normalizedEmail)
        {
            normalizedEmail = string.Empty;
            if (!MailAddress.TryCreate(rawEmail.Trim(), out MailAddress? address))
            {
                return false;
            }

            normalizedEmail = address.Address.Trim().ToLowerInvariant();
            return normalizedEmail.Length <= 254;
        }
    }
}
