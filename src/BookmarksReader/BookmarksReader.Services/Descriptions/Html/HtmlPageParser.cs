using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BookmarksReader.Services.Descriptions.Html;

/// <summary>Static content of an HTML page: title, keywords and cleaned markup.</summary>
/// <param name="Title">Text of the <c>title</c> element, if present.</param>
/// <param name="Keywords">Values of the <c>meta name="keywords"</c> tag, if present.</param>
/// <param name="Html">Page markup without scripts, styles, media, images and comments.</param>
public sealed record HtmlPageContent(string? Title, IReadOnlyList<string>? Keywords, string Html);

/// <summary>
/// Extracts the title and keywords of an HTML page and cleans its markup so that only static
/// HTML structure and text remain: scripts, styles, media, images, embedded content and comments
/// are removed together with attributes that reference external files or contain code.
/// </summary>
public static class HtmlPageParser
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private static readonly char[] KeywordSeparators = { ',', '\uFF0C' };

    private static readonly string[] UnsafeUrlPrefixes = { "javascript:", "vbscript:", "data:" };

    private static readonly HashSet<string> RawTextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "title",
    };

    private static readonly HashSet<string> SkippedContentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "template", "svg", "canvas", "video", "audio", "picture",
        "iframe", "object", "applet", "noembed", "noframes",
    };

    private static readonly HashSet<string> DroppedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "img", "link", "meta", "base", "source", "track", "embed", "param", "area", "map",
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta",
        "param", "source", "track", "wbr",
    };

    private static readonly HashSet<string> HeadContentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "meta", "link", "style", "script", "base", "noscript", "template",
    };

    private static readonly HashSet<string> RemovedAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "style", "src", "srcset", "sizes", "poster", "background", "action", "formaction",
        "ping", "manifest", "profile", "usemap", "integrity", "crossorigin", "xlink:href",
        "srcdoc", "longdesc", "archive", "codebase",
    };

    /// <summary>Reads the title and keywords and returns the cleaned page markup.</summary>
    public static HtmlPageContent Parse(string html)
    {
        ArgumentNullException.ThrowIfNull(html);

        var (title, keywords) = ExtractMetadata(html);
        return new HtmlPageContent(title, keywords, Sanitize(html));
    }

    private static (string? Title, IReadOnlyList<string>? Keywords) ExtractMetadata(string html)
    {
        string? title = null;
        var keywords = new List<string>();
        var seenKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var index = 0;
        while (index < html.Length)
        {
            var tagStart = html.IndexOf('<', index);
            if (tagStart < 0 || tagStart + 1 >= html.Length)
            {
                break;
            }

            var next = html[tagStart + 1];
            if (next == '!')
            {
                index = SkipDeclaration(html, tagStart);
                continue;
            }

            if (next == '?')
            {
                var end = html.IndexOf('>', tagStart + 2);
                index = end < 0 ? html.Length : end + 1;
                continue;
            }

            if (next == '/')
            {
                var end = FindTagEnd(html, tagStart + 2);
                index = end < 0 ? html.Length : end + 1;
                continue;
            }

            if (!char.IsAsciiLetter(next))
            {
                index = tagStart + 1;
                continue;
            }

            var tagEnd = FindTagEnd(html, tagStart + 1);
            if (tagEnd < 0)
            {
                break;
            }

            ParseTag(html, tagStart + 1, tagEnd, out var name, out var attributes, out var selfClosing);
            var lowerName = name.ToLowerInvariant();
            index = tagEnd + 1;

            if (RawTextTags.Contains(lowerName))
            {
                if (lowerName == "title" && title is null)
                {
                    var closeStart = IndexOfClosingTag(html, "title", index);
                    if (closeStart >= 0)
                    {
                        title = NormalizeText(html[index..closeStart]);
                        var closeEnd = FindTagEnd(html, closeStart + 2);
                        index = closeEnd < 0 ? html.Length : closeEnd + 1;
                    }
                    else
                    {
                        index = html.Length;
                    }
                }
                else
                {
                    index = SkipElementContent(html, lowerName, index);
                }

                continue;
            }

            if (lowerName == "meta")
            {
                string? metaName = null;
                string? content = null;

                foreach (var attribute in attributes)
                {
                    if (attribute.Name.Equals("name", StringComparison.OrdinalIgnoreCase))
                    {
                        metaName = attribute.Value;
                    }
                    else if (attribute.Name.Equals("content", StringComparison.OrdinalIgnoreCase))
                    {
                        content = attribute.Value;
                    }
                }

                if (metaName is not null && content is not null &&
                    WebUtility.HtmlDecode(metaName).Trim().Equals("keywords", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var part in WebUtility.HtmlDecode(content).Split(KeywordSeparators, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var keyword = Whitespace.Replace(part, " ").Trim();
                        if (keyword.Length > 0 && seenKeywords.Add(keyword))
                        {
                            keywords.Add(keyword);
                        }
                    }
                }

                continue;
            }

            if (!selfClosing && SkippedContentTags.Contains(lowerName))
            {
                index = SkipElementContent(html, lowerName, index);
            }
        }

        return (title, keywords.Count == 0 ? null : keywords);
    }

    private static string Sanitize(string html)
    {
        var output = new StringBuilder(html.Length);
        var index = 0;

        while (index < html.Length)
        {
            var tagStart = html.IndexOf('<', index);
            if (tagStart < 0)
            {
                output.Append(html, index, html.Length - index);
                break;
            }

            if (tagStart > index)
            {
                output.Append(html, index, tagStart - index);
            }

            if (tagStart + 1 >= html.Length)
            {
                output.Append('<');
                break;
            }

            var next = html[tagStart + 1];
            if (next == '!')
            {
                index = SkipDeclaration(html, tagStart);
                continue;
            }

            if (next == '?')
            {
                var end = html.IndexOf('>', tagStart + 2);
                index = end < 0 ? html.Length : end + 1;
                continue;
            }

            if (next == '/')
            {
                var tagEnd = FindTagEnd(html, tagStart + 2);
                if (tagEnd < 0)
                {
                    break;
                }

                ParseTag(html, tagStart + 2, tagEnd, out var closeName, out _, out _);
                var lowerClose = closeName.ToLowerInvariant();
                index = tagEnd + 1;

                if (lowerClose.Length == 0 ||
                    lowerClose == "head" ||
                    DroppedTags.Contains(lowerClose) ||
                    SkippedContentTags.Contains(lowerClose) ||
                    VoidTags.Contains(lowerClose))
                {
                    continue;
                }

                output.Append("</").Append(lowerClose).Append('>');
                continue;
            }

            if (!char.IsAsciiLetter(next))
            {
                output.Append('<');
                index = tagStart + 1;
                continue;
            }

            var startTagEnd = FindTagEnd(html, tagStart + 1);
            if (startTagEnd < 0)
            {
                break;
            }

            ParseTag(html, tagStart + 1, startTagEnd, out var name, out var attributes, out var selfClosing);
            var lowerName = name.ToLowerInvariant();
            index = startTagEnd + 1;

            if (lowerName == "head")
            {
                if (!selfClosing)
                {
                    index = SkipHead(html, index);
                }

                continue;
            }

            if (SkippedContentTags.Contains(lowerName))
            {
                if (!selfClosing)
                {
                    index = SkipElementContent(html, lowerName, index);
                }

                continue;
            }

            if (DroppedTags.Contains(lowerName))
            {
                continue;
            }

            output.Append('<').Append(lowerName);
            AppendAttributes(output, lowerName, attributes);

            if (selfClosing && !VoidTags.Contains(lowerName))
            {
                output.Append(" />");
            }
            else
            {
                output.Append('>');
            }
        }

        return output.ToString().Trim();
    }

    private static int SkipHead(string html, int index)
    {
        var position = index;

        while (position < html.Length)
        {
            var tagStart = html.IndexOf('<', position);
            if (tagStart < 0 || tagStart + 1 >= html.Length)
            {
                return html.Length;
            }

            var next = html[tagStart + 1];
            if (next == '!')
            {
                position = SkipDeclaration(html, tagStart);
                continue;
            }

            if (next == '?')
            {
                var end = html.IndexOf('>', tagStart + 2);
                position = end < 0 ? html.Length : end + 1;
                continue;
            }

            if (next == '/')
            {
                var tagEnd = FindTagEnd(html, tagStart + 2);
                if (tagEnd < 0)
                {
                    return html.Length;
                }

                ParseTag(html, tagStart + 2, tagEnd, out var closeName, out _, out _);
                position = tagEnd + 1;

                if (closeName.Equals("head", StringComparison.OrdinalIgnoreCase))
                {
                    return position;
                }

                continue;
            }

            if (!char.IsAsciiLetter(next))
            {
                position = tagStart + 1;
                continue;
            }

            var startTagEnd = FindTagEnd(html, tagStart + 1);
            if (startTagEnd < 0)
            {
                return html.Length;
            }

            ParseTag(html, tagStart + 1, startTagEnd, out var name, out _, out var selfClosing);
            var lowerName = name.ToLowerInvariant();

            // Body content started without an explicit closing head tag.
            if (lowerName is "body" or "html")
            {
                return tagStart;
            }

            if (!HeadContentTags.Contains(lowerName))
            {
                return tagStart;
            }

            position = startTagEnd + 1;

            if (!selfClosing && (RawTextTags.Contains(lowerName) || lowerName is "noscript" or "template"))
            {
                position = SkipElementContent(html, lowerName, position);
            }
        }

        return html.Length;
    }

    private static int SkipElementContent(string html, string tagName, int index)
    {
        if (RawTextTags.Contains(tagName))
        {
            var closeStart = IndexOfClosingTag(html, tagName, index);
            if (closeStart < 0)
            {
                return html.Length;
            }

            var closeEnd = FindTagEnd(html, closeStart + 2);
            return closeEnd < 0 ? html.Length : closeEnd + 1;
        }

        var depth = 1;
        var position = index;

        while (position < html.Length)
        {
            var tagStart = html.IndexOf('<', position);
            if (tagStart < 0 || tagStart + 1 >= html.Length)
            {
                return html.Length;
            }

            if (html.AsSpan(tagStart).StartsWith("<!--"))
            {
                var commentEnd = html.IndexOf("-->", tagStart + 4, StringComparison.Ordinal);
                if (commentEnd < 0)
                {
                    return html.Length;
                }

                position = commentEnd + 3;
                continue;
            }

            var next = html[tagStart + 1];
            if (next == '/')
            {
                var tagEnd = FindTagEnd(html, tagStart + 2);
                if (tagEnd < 0)
                {
                    return html.Length;
                }

                ParseTag(html, tagStart + 2, tagEnd, out var closeName, out _, out _);
                if (closeName.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                {
                    depth--;
                    if (depth == 0)
                    {
                        return tagEnd + 1;
                    }
                }

                position = tagEnd + 1;
                continue;
            }

            if (char.IsAsciiLetter(next))
            {
                var tagEnd = FindTagEnd(html, tagStart + 1);
                if (tagEnd < 0)
                {
                    return html.Length;
                }

                ParseTag(html, tagStart + 1, tagEnd, out var name, out _, out var selfClosing);
                if (!selfClosing && name.Equals(tagName, StringComparison.OrdinalIgnoreCase))
                {
                    depth++;
                }

                position = tagEnd + 1;
                continue;
            }

            position = tagStart + 1;
        }

        return html.Length;
    }

    private static int SkipDeclaration(string html, int tagStart)
    {
        if (html.AsSpan(tagStart).StartsWith("<!--"))
        {
            var commentEnd = html.IndexOf("-->", tagStart + 4, StringComparison.Ordinal);
            return commentEnd < 0 ? html.Length : commentEnd + 3;
        }

        if (html.AsSpan(tagStart).StartsWith("<![CDATA["))
        {
            var cdataEnd = html.IndexOf("]]>", tagStart + 9, StringComparison.Ordinal);
            return cdataEnd < 0 ? html.Length : cdataEnd + 3;
        }

        var end = html.IndexOf('>', tagStart + 2);
        return end < 0 ? html.Length : end + 1;
    }

    private static int FindTagEnd(string html, int start)
    {
        char quote = '\0';

        for (var i = start; i < html.Length; i++)
        {
            var current = html[i];
            if (quote != '\0')
            {
                if (current == quote)
                {
                    quote = '\0';
                }
            }
            else if (current is '"' or '\'')
            {
                quote = current;
            }
            else if (current == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfClosingTag(string html, string tagName, int start)
    {
        var position = start;

        while (position < html.Length)
        {
            var tagStart = html.IndexOf("</", position, StringComparison.Ordinal);
            if (tagStart < 0)
            {
                return -1;
            }

            var nameStart = tagStart + 2;
            var nameEnd = nameStart;
            while (nameEnd < html.Length &&
                   (char.IsLetterOrDigit(html[nameEnd]) || html[nameEnd] is '-' or ':'))
            {
                nameEnd++;
            }

            if (nameEnd - nameStart == tagName.Length &&
                string.Compare(html, nameStart, tagName, 0, tagName.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
                (nameEnd >= html.Length || char.IsWhiteSpace(html[nameEnd]) || html[nameEnd] is '>' or '/'))
            {
                return tagStart;
            }

            position = nameStart;
        }

        return -1;
    }

    private static void ParseTag(
        string html,
        int start,
        int end,
        out string name,
        out List<HtmlAttribute> attributes,
        out bool selfClosing)
    {
        attributes = new List<HtmlAttribute>();
        selfClosing = false;

        var position = start;
        var nameStart = position;
        while (position < end &&
               !char.IsWhiteSpace(html[position]) &&
               html[position] is not ('/' or '>'))
        {
            position++;
        }

        name = html[nameStart..position];

        while (position < end)
        {
            while (position < end && (char.IsWhiteSpace(html[position]) || html[position] == '/'))
            {
                position++;
            }

            if (position >= end)
            {
                break;
            }

            var attributeStart = position;
            while (position < end &&
                   !char.IsWhiteSpace(html[position]) &&
                   html[position] is not ('=' or '/' or '>'))
            {
                position++;
            }

            if (position == attributeStart)
            {
                position++;
                continue;
            }

            var attributeName = html[attributeStart..position];
            string? attributeValue = null;

            while (position < end && char.IsWhiteSpace(html[position]))
            {
                position++;
            }

            if (position < end && html[position] == '=')
            {
                position++;

                while (position < end && char.IsWhiteSpace(html[position]))
                {
                    position++;
                }

                if (position < end && html[position] is '"' or '\'')
                {
                    var quote = html[position++];
                    var valueStart = position;

                    while (position < end && html[position] != quote)
                    {
                        position++;
                    }

                    attributeValue = html[valueStart..position];
                    if (position < end)
                    {
                        position++;
                    }
                }
                else
                {
                    var valueStart = position;

                    while (position < end && !char.IsWhiteSpace(html[position]) && html[position] != '>')
                    {
                        position++;
                    }

                    attributeValue = html[valueStart..position];
                }
            }

            attributes.Add(new HtmlAttribute(attributeName, attributeValue));
        }

        var tail = end - 1;
        while (tail >= start && char.IsWhiteSpace(html[tail]))
        {
            tail--;
        }

        if (tail >= start && html[tail] == '/')
        {
            selfClosing = true;
        }
    }

    private static void AppendAttributes(StringBuilder output, string tagName, List<HtmlAttribute> attributes)
    {
        foreach (var attribute in attributes)
        {
            var name = attribute.Name.ToLowerInvariant();

            if (!IsValidAttributeName(name) ||
                name.StartsWith("on", StringComparison.Ordinal) ||
                name.StartsWith("data-", StringComparison.Ordinal) ||
                RemovedAttributes.Contains(name))
            {
                continue;
            }

            if (name == "href" && !tagName.Equals("a", StringComparison.Ordinal))
            {
                continue;
            }

            var value = WebUtility.HtmlDecode(attribute.Value ?? string.Empty);

            if (name == "href" && IsUnsafeUrl(value))
            {
                continue;
            }

            output.Append(' ').Append(name);

            if (attribute.Value is not null)
            {
                output.Append("=\"").Append(EscapeAttributeValue(value)).Append('"');
            }
        }
    }

    private static bool IsValidAttributeName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        if (!char.IsAsciiLetter(name[0]) && name[0] is not ('_' or ':'))
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.' or ':'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsUnsafeUrl(string value)
    {
        var normalized = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character > ' ' && character != '\u007F')
            {
                normalized.Append(character);
            }
        }

        var candidate = normalized.ToString();
        foreach (var prefix in UnsafeUrlPrefixes)
        {
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string EscapeAttributeValue(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static string NormalizeText(string raw) => Whitespace.Replace(WebUtility.HtmlDecode(raw), " ").Trim();

    private readonly record struct HtmlAttribute(string Name, string? Value);
}
