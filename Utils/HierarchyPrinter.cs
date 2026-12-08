using Il2CppTMPro;

namespace EditPlayerData.Utils;

using System.Collections.Generic;
using System.Text;
using BTD_Mod_Helper;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;

public static class HierarchyPrinter
{
    public static void PrintTree(GameObject root)
    {
        if (root == null)
        {
            ModHelper.Log<EditPlayerData>("[Tree] root is null");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine();
        AppendNode(sb, root.transform, "", isLast: true, isRoot: true);
        ModHelper.Log<EditPlayerData>(sb.ToString().TrimEnd());
    }

    private static void AppendNode(
        StringBuilder sb,
        Transform current,
        string indent,
        bool isLast,
        bool isRoot)
    {
        if (current == null)
            return;

        string connector = isRoot ? "" : (isLast ? "└── " : "├── ");
        string activeTag = current.gameObject.activeSelf ? "" : " [inactive]";
        string textInfo = ExtractText(current.gameObject);

        sb.Append(indent)
          .Append(connector)
          .Append(current.name)
          .Append(activeTag);

        if (!string.IsNullOrEmpty(textInfo))
        {
            sb.Append(" -> ").Append(textInfo);
        }

        sb.AppendLine();

        string childIndent = isRoot ? "" : indent + (isLast ? "    " : "│   ");
        int childCount = current.childCount;

        for (int i = 0; i < childCount; i++)
        {
            Transform child = current.GetChild(i);
            if (child == null)
                continue;

            AppendNode(sb, child, childIndent, i == childCount - 1, isRoot: false);
        }
    }

    private static string ExtractText(GameObject go)
    {
        var parts = new List<string>();

        // TextMeshPro (UGUI / 3D TMP_Text covers both TMP_Text and TextMeshProUGUI)
        var tmp = go.GetComponent(Il2CppType.Of<TMP_Text>())?.TryCast<TMP_Text>();
        if (tmp != null)
        {
            parts.Add($"TMP: \"{EscapeNewlines(tmp.text)}\"");
        }

        // Legacy UnityEngine.UI.Text
        var uiText = go.GetComponent(Il2CppType.Of<Text>())?.TryCast<Text>();
        if (uiText != null)
        {
            parts.Add($"Text: \"{EscapeNewlines(uiText.text)}\"");
        }

        return string.Join(" | ", parts);
    }

    private static string EscapeNewlines(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value.Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\r");
    }
}