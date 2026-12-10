using UnityEngine;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace UnityGitControl.Editor
{
    internal static class WorkspaceUI
    {
        internal static VisualElement NavIcon(string tab)
        {
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.AddToClassList("ugc-nav-icon");
            icon.generateVisualContent += ctx =>
            {
                var pen = ctx.painter2D;
                pen.strokeColor = icon.resolvedStyle.color;
                pen.lineWidth = 1.5f;
                void Line(float x, float y, float x2, float y2)
                {
                    pen.BeginPath(); pen.MoveTo(new Vector2(x, y)); pen.LineTo(new Vector2(x2, y2)); pen.Stroke();
                }
                void Circle(float x, float y, float radius)
                {
                    pen.BeginPath(); pen.Arc(new Vector2(x, y), radius, 0, 360); pen.Stroke();
                }
                switch (tab)
                {
                    case "changes-tab":
                        Line(2, 4, 6, 4); Line(6, 4, 8, 6); Line(8, 6, 14, 6);
                        Line(14, 6, 14, 13); Line(14, 13, 2, 13); Line(2, 13, 2, 4); break;
                    case "sync-tab":
                        Line(2, 5, 13, 5); Line(10, 2, 13, 5); Line(10, 8, 13, 5);
                        Line(14, 11, 3, 11); Line(6, 8, 3, 11); Line(6, 14, 3, 11); break;
                    case "locks-tab":
                        Circle(8, 6, 3); Line(3, 8, 13, 8); Line(13, 8, 13, 14); Line(13, 14, 3, 14); Line(3, 14, 3, 8); break;
                    case "history-tab":
                        Circle(8, 8, 6); Line(8, 4, 8, 8); Line(8, 8, 11, 10); break;
                    case "branches-tab":
                        Circle(4, 3, 2); Circle(4, 13, 2); Circle(12, 4, 2);
                        Line(4, 5, 4, 11); Line(12, 6, 12, 8); Line(12, 8, 4, 11); break;
                }
            };
            return icon;
        }

        internal static VisualElement Box(VisualElement parent, string style)
        {
            var box = new VisualElement();
            box.AddToClassList(style);
            parent.Add(box);
            return box;
        }

        internal static Label Cell(VisualElement row, string style, string text = "")
        {
            var cell = new Label(text) { enableRichText = false };
            cell.AddToClassList("ugc-cell");
            cell.AddToClassList(style);
            row.Add(cell);
            return cell;
        }

        internal static VisualElement Header(VisualElement parent, params (string title, string style)[] columns)
        {
            var header = Box(parent, "ugc-columns");
            foreach (var column in columns) Cell(header, column.style, column.title);
            return header;
        }

        internal static ToolbarSearchField Search(VisualElement parent, string id, string hint)
        {
            var field = new ToolbarSearchField { name = id, tooltip = hint };
            field.Q<TextField>().textEdition.placeholder = hint;
            field.AddToClassList("ugc-search");
            parent.Add(field);
            return field;
        }
    }
}
