using System;

namespace QuickAI
{
    internal static class ApiEndpoint
    {
        internal const string OpenAI = "https://api.openai.com/v1/responses";
        internal const string DeepSeek = "https://api.deepseek.com/chat/completions";
        private const string ChatPath = "/chat/completions";

        // Bind a saved key to one canonical HTTPS destination, including the tenant path.
        internal static bool TryNormalizeCustom(string input, out string endpoint)
        {
            endpoint = null;
            string value = (input ?? "").Trim();
            if (value.Length == 0 || value.Length > 1024 || value.IndexOfAny(new[] { '?', '#', '@', '\\' }) >= 0)
                return false;
            foreach (char c in value)
                if (Char.IsControl(c) || Char.IsWhiteSpace(c)) return false;

            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsWellFormedOriginalString() ||
                uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Port == 0) return false;
            string path = uri.AbsolutePath.TrimEnd('/');
            if (path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)) return false;
            if (!path.EndsWith(ChatPath, StringComparison.Ordinal))
                path += ChatPath;
            string destination = uri.GetLeftPart(UriPartial.Authority) + path;
            if (destination.Length > 1024 || destination == DeepSeek || destination == OpenAI) return false;
            endpoint = destination;
            return true;
        }

        internal static string Name(string endpoint)
        {
            if (endpoint == OpenAI) return "OpenAI";
            if (endpoint == DeepSeek) return "DeepSeek";
            Uri uri;
            return Uri.TryCreate(endpoint, UriKind.Absolute, out uri) ? uri.Authority : "自定义接口";
        }
    }
}
