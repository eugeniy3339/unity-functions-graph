using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace FunctionGraphs.EditorUI
{
    /// <summary>
    /// UI Toolkit editor for a serialized <see cref="FunctionGraph"/>.
    /// This class only draws and handles input. All data lives in the serialized property
    /// (so Undo, prefab overrides and multi-object editing keep working), and all math is done by
    /// a FunctionGraph snapshot read from that property.
    ///
    /// Controls:
    ///   Double-click graph ... add key          Drag key ........ move key
    ///   Drag tangent handle .. edit tangent     Right-click ..... menu (tangent mode, delete, add)
    ///   Delete / Backspace ... delete selected key
    ///   Drag empty space or middle mouse button ... pan the view
    ///   Ctrl/Cmd + mouse wheel ... zoom around the cursor      "Fit" button ... reset the view
    /// </summary>
    public class FunctionGraphView : VisualElement
    {
        // serialized key field names
        const string KX = nameof(GraphKey.x);
        const string KY = nameof(GraphKey.y);
        const string KIn = nameof(GraphKey.inTangent);
        const string KOut = nameof(GraphKey.outTangent);
        const string KMode = nameof(GraphKey.tangentMode);

        // layout
        const float MarginLeft = 46f;
        const float MarginRight = 16f;
        const float MarginTop = 12f;
        const float MarginBottom = 22f;
        const float CanvasHeight = 230f;

        // interaction
        const float KeyRadius = 4.5f;
        const float KeyHitRadius = 9f;
        const float TangentHitRadius = 8f;
        const float TangentLength = 42f;
        const float KeyEpsilon = 1e-4f;
        const int CircleSegments = 16;

        static readonly Color BackgroundColor = new Color(0.13f, 0.13f, 0.13f, 1f);
        static readonly Color OutsideDomainColor = new Color(0.09f, 0.09f, 0.09f, 1f);
        static readonly Color BorderColor = new Color(0.35f, 0.35f, 0.35f, 1f);
        static readonly Color GridColor = new Color(1f, 1f, 1f, 0.07f);
        static readonly Color AxisColor = new Color(1f, 1f, 1f, 0.28f);
        static readonly Color ExpressionColor = new Color(0.40f, 0.70f, 1.00f, 0.90f);
        static readonly Color DrawnColor = new Color(0.50f, 0.90f, 0.50f, 0.95f);
        static readonly Color ResultColor = new Color(1.00f, 0.75f, 0.25f, 1.00f);
        static readonly Color SelectedColor = new Color(1.00f, 0.45f, 0.20f, 1.00f);
        static readonly Color TangentColor = new Color(1.00f, 1.00f, 1.00f, 0.60f);

        enum DragKind { None, Key, InTangent, OutTangent, Pan }

        readonly SerializedObject so;
        readonly string path;

        FunctionGraph graph;
        float viewXMin = 0f;
        float viewXMax = 1f;
        float viewYMin = -1f;
        float viewYMax = 1f;
        Vector2 panStartPos;
        float panStartXMin, panStartXMax, panStartYMin, panStartYMax;
        int selected = -1;
        DragKind drag = DragKind.None;
        int dragUndoGroup;

        // UI
        readonly TextField expressionField;
        readonly Label errorLabel;
        readonly EnumField modeField;
        readonly Toggle limitDomainToggle;
        readonly FloatField domainMinField;
        readonly FloatField domainMaxField;
        readonly VisualElement canvas;
        readonly Label yMaxLabel, yMinLabel, xMinLabel, xMaxLabel;
        readonly Label legendLabel;
        readonly Label hoverLabel;
        readonly FloatField viewXMinField;
        readonly FloatField viewXMaxField;
        readonly FloatField viewYMinField;
        readonly FloatField viewYMaxField;
        readonly VisualElement keyRow;
        readonly FloatField keyXField;
        readonly FloatField keyYField;
        readonly EnumField tangentField;

        public FunctionGraphView(SerializedProperty property)
        {
            so = property.serializedObject;
            path = property.propertyPath;

            style.marginTop = 2;
            style.marginBottom = 4;

            // ---- typed function
            expressionField = new TextField { isDelayed = true };
            expressionField.tooltip = "Formula in x, e.g.  sin(x * 2 * pi) * 0.5 + 2x^2.  Press Enter to apply.";
            Grow(expressionField);
            expressionField.RegisterValueChangedCallback(e =>
                Edit(r => r.FindPropertyRelative(FunctionGraph.ExpressionField).stringValue = e.newValue, true));
            Add(Row(Caption("f(x) ="), expressionField));

            errorLabel = new Label();
            errorLabel.style.color = new Color(1f, 0.45f, 0.45f);
            errorLabel.style.whiteSpace = WhiteSpace.Normal;
            errorLabel.style.display = DisplayStyle.None;
            Add(errorLabel);

            // ---- combine mode + domain
            modeField = new EnumField(CombineMode.Add);
            modeField.tooltip = "How the typed formula and the drawn curve are merged.";
            Grow(modeField);
            modeField.RegisterValueChangedCallback(e =>
                Edit(r => r.FindPropertyRelative(FunctionGraph.ModeField).enumValueIndex = (int)(CombineMode)e.newValue, true));
            Add(Row(Caption("Combine"), modeField));

            domainMinField = new FloatField { isDelayed = true };
            domainMaxField = new FloatField { isDelayed = true };
            Grow(domainMinField);
            Grow(domainMaxField);
            domainMinField.RegisterValueChangedCallback(e => OnDomainEdited(true, e.newValue));
            domainMaxField.RegisterValueChangedCallback(e => OnDomainEdited(false, e.newValue));
            limitDomainToggle = new Toggle { tooltip = "Limit the function to this domain. When off, the function is defined for every x." };
            limitDomainToggle.style.flexShrink = 0;
            limitDomainToggle.RegisterValueChangedCallback(e =>
                Edit(r => r.FindPropertyRelative(FunctionGraph.LimitDomainField).boolValue = e.newValue, true));
            Add(Row(Caption("Domain"), limitDomainToggle, domainMinField, domainMaxField));

            // ---- canvas
            canvas = new VisualElement { focusable = true };
            canvas.style.height = CanvasHeight;
            canvas.style.marginTop = 4;
            canvas.generateVisualContent += OnGenerate;
            canvas.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                LayoutAxisLabels();
                canvas.MarkDirtyRepaint();
            });
            canvas.RegisterCallback<PointerDownEvent>(OnPointerDown);
            canvas.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            canvas.RegisterCallback<PointerUpEvent>(OnPointerUp);
            canvas.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            canvas.RegisterCallback<PointerLeaveEvent>(_ => { if (drag == DragKind.None) hoverLabel.text = ""; });
            canvas.RegisterCallback<KeyDownEvent>(OnKeyDown);
            canvas.RegisterCallback<WheelEvent>(OnWheel);
            canvas.AddManipulator(new ContextualMenuManipulator(BuildMenu));

            yMaxLabel = MakeAxisLabel(TextAnchor.UpperRight);
            yMinLabel = MakeAxisLabel(TextAnchor.UpperRight);
            xMinLabel = MakeAxisLabel(TextAnchor.UpperLeft);
            xMaxLabel = MakeAxisLabel(TextAnchor.UpperRight);
            canvas.Add(yMaxLabel);
            canvas.Add(yMinLabel);
            canvas.Add(xMinLabel);
            canvas.Add(xMaxLabel);
            Add(canvas);

            // ---- legend + hover readout
            legendLabel = new Label();
            legendLabel.enableRichText = true;
            legendLabel.style.fontSize = 10;
            legendLabel.style.flexGrow = 1;
            hoverLabel = new Label();
            hoverLabel.style.fontSize = 10;
            hoverLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            var infoRow = Row(legendLabel, hoverLabel);
            infoRow.style.justifyContent = Justify.SpaceBetween;
            Add(infoRow);

            // ---- view range
            viewXMinField = new FloatField { isDelayed = true };
            viewXMaxField = new FloatField { isDelayed = true };
            viewYMinField = new FloatField { isDelayed = true };
            viewYMaxField = new FloatField { isDelayed = true };
            Grow(viewXMinField);
            Grow(viewXMaxField);
            Grow(viewYMinField);
            Grow(viewYMaxField);
            viewXMinField.RegisterValueChangedCallback(e =>
            {
                if (e.newValue < viewXMax - 1e-4f) viewXMin = e.newValue;
                ViewChanged();
            });
            viewXMaxField.RegisterValueChangedCallback(e =>
            {
                if (e.newValue > viewXMin + 1e-4f) viewXMax = e.newValue;
                ViewChanged();
            });
            viewYMinField.RegisterValueChangedCallback(e =>
            {
                if (e.newValue < viewYMax - 1e-4f) viewYMin = e.newValue;
                ViewChanged();
            });
            viewYMaxField.RegisterValueChangedCallback(e =>
            {
                if (e.newValue > viewYMin + 1e-4f) viewYMax = e.newValue;
                ViewChanged();
            });
            var fitButton = new Button(() => { FitView(); ViewChanged(); }) { text = "Fit" };
            fitButton.tooltip = "Show the whole domain and all values";
            Add(Row(Caption("View X"), viewXMinField, viewXMaxField));
            Add(Row(Caption("View Y"), viewYMinField, viewYMaxField, fitButton));

            // ---- selected key
            keyXField = new FloatField { isDelayed = true };
            keyYField = new FloatField { isDelayed = true };
            tangentField = new EnumField(TangentMode.Auto);
            Grow(keyXField);
            Grow(keyYField);
            Grow(tangentField);
            keyXField.RegisterValueChangedCallback(e =>
            {
                if (selected >= 0) MoveKey(selected, e.newValue, graph.GetKey(selected).y);
            });
            keyYField.RegisterValueChangedCallback(e =>
            {
                if (selected >= 0) MoveKey(selected, graph.GetKey(selected).x, e.newValue);
            });
            tangentField.RegisterValueChangedCallback(e =>
            {
                if (selected >= 0) SetTangentMode(selected, (TangentMode)e.newValue);
            });
            var deleteButton = new Button(() => { if (selected >= 0) DeleteKey(selected); }) { text = "X" };
            deleteButton.tooltip = "Delete selected key";
            keyRow = Row(Caption("Key x / y"), keyXField, keyYField, tangentField, deleteButton);
            Add(keyRow);

            // Re-read whenever the serialized data changes from outside (undo/redo, other inspectors...).
            this.TrackSerializedObjectValue(so, _ => Refresh());

            Refresh(true);
        }

        // =====================================================================
        // Data access (everything goes through the SerializedProperty)
        // =====================================================================

        SerializedProperty Root()
        {
            so.UpdateIfRequiredOrScript();
            return so.FindProperty(path);
        }

        void Edit(Action<SerializedProperty> edit, bool fit = false)
        {
            edit(Root());
            so.ApplyModifiedProperties();
            Refresh(fit);
        }

        void EditKey(int index, Action<SerializedProperty> edit)
        {
            var arr = Root().FindPropertyRelative(FunctionGraph.KeysField);
            if (index < 0 || index >= arr.arraySize) return;
            edit(arr.GetArrayElementAtIndex(index));
            so.ApplyModifiedProperties();
            Refresh();
        }

        FunctionGraph ReadSnapshot()
        {
            var root = Root();
            var keysProp = root.FindPropertyRelative(FunctionGraph.KeysField);
            var list = new System.Collections.Generic.List<GraphKey>(keysProp.arraySize);
            for (int i = 0; i < keysProp.arraySize; i++)
            {
                var e = keysProp.GetArrayElementAtIndex(i);
                list.Add(new GraphKey
                {
                    x = e.FindPropertyRelative(KX).floatValue,
                    y = e.FindPropertyRelative(KY).floatValue,
                    inTangent = e.FindPropertyRelative(KIn).floatValue,
                    outTangent = e.FindPropertyRelative(KOut).floatValue,
                    tangentMode = (TangentMode)e.FindPropertyRelative(KMode).enumValueIndex,
                });
            }

            return new FunctionGraph(
                root.FindPropertyRelative(FunctionGraph.DomainMinField).floatValue,
                root.FindPropertyRelative(FunctionGraph.DomainMaxField).floatValue,
                (CombineMode)root.FindPropertyRelative(FunctionGraph.ModeField).enumValueIndex,
                root.FindPropertyRelative(FunctionGraph.ExpressionField).stringValue,
                list,
                root.FindPropertyRelative(FunctionGraph.LimitDomainField).boolValue);
        }

        void Refresh(bool fit = false)
        {
            graph = ReadSnapshot();
            if (selected >= graph.KeyCount) selected = graph.KeyCount - 1;

            expressionField.SetValueWithoutNotify(graph.Expression);
            modeField.SetValueWithoutNotify(graph.Mode);
            domainMinField.SetValueWithoutNotify(graph.DomainMin);
            domainMaxField.SetValueWithoutNotify(graph.DomainMax);
            limitDomainToggle.SetValueWithoutNotify(graph.LimitDomain);
            domainMinField.SetEnabled(graph.LimitDomain);
            domainMaxField.SetEnabled(graph.LimitDomain);

            string error = graph.Mode == CombineMode.DrawnOnly ? null : graph.ExpressionError;
            errorLabel.text = error ?? "";
            errorLabel.style.display = string.IsNullOrEmpty(error) ? DisplayStyle.None : DisplayStyle.Flex;

            if (fit) FitView();

            UpdateViewFields();
            UpdateKeyRow();
            UpdateLegend();
            UpdateAxisLabels();
            canvas.MarkDirtyRepaint();
        }

        void OnDomainEdited(bool isMin, float value)
        {
            Edit(r =>
            {
                var pMin = r.FindPropertyRelative(FunctionGraph.DomainMinField);
                var pMax = r.FindPropertyRelative(FunctionGraph.DomainMaxField);
                float min = pMin.floatValue;
                float max = pMax.floatValue;
                if (isMin) { min = value; max = Mathf.Max(max, min); }
                else { max = value; min = Mathf.Min(min, max); }
                pMin.floatValue = min;
                pMax.floatValue = max;
            }, true);
        }

        // =====================================================================
        // Key operations
        // =====================================================================

        bool ShowExpression { get { return graph.Mode != CombineMode.DrawnOnly && graph.HasExpression; } }
        bool ShowDrawn { get { return graph.Mode != CombineMode.ExpressionOnly; } }
        bool ShowResult { get { return graph.Mode == CombineMode.Add || graph.Mode == CombineMode.Multiply; } }

        void AddKey(float x, float y)
        {
            if (graph.LimitDomain) x = Mathf.Clamp(x, graph.DomainMin, graph.DomainMax);

            int index = 0;
            for (int i = 0; i < graph.KeyCount; i++)
            {
                float kx = graph.GetKey(i).x;
                if (Mathf.Abs(kx - x) < KeyEpsilon)
                {
                    selected = i;
                    Refresh();
                    return;
                }
                if (kx < x) index = i + 1;
            }

            var arr = Root().FindPropertyRelative(FunctionGraph.KeysField);
            arr.InsertArrayElementAtIndex(index);
            var e = arr.GetArrayElementAtIndex(index);
            e.FindPropertyRelative(KX).floatValue = x;
            e.FindPropertyRelative(KY).floatValue = y;
            e.FindPropertyRelative(KIn).floatValue = 0f;
            e.FindPropertyRelative(KOut).floatValue = 0f;
            e.FindPropertyRelative(KMode).enumValueIndex = (int)TangentMode.Auto;
            selected = index;
            so.ApplyModifiedProperties();
            Refresh();
        }

        void DeleteKey(int index)
        {
            var arr = Root().FindPropertyRelative(FunctionGraph.KeysField);
            if (index < 0 || index >= arr.arraySize) return;
            arr.DeleteArrayElementAtIndex(index);
            selected = Mathf.Min(selected, arr.arraySize - 1);
            so.ApplyModifiedProperties();
            Refresh();
        }

        /// <summary>Moves a key, keeping it inside the domain and between its neighbours so the order never changes.</summary>
        void MoveKey(int index, float x, float y)
        {
            float min = graph.LimitDomain ? graph.DomainMin : float.NegativeInfinity;
            float max = graph.LimitDomain ? graph.DomainMax : float.PositiveInfinity;
            if (index > 0) min = Mathf.Max(min, graph.GetKey(index - 1).x + KeyEpsilon);
            if (index < graph.KeyCount - 1) max = Mathf.Min(max, graph.GetKey(index + 1).x - KeyEpsilon);
            x = min > max ? graph.GetKey(index).x : Mathf.Clamp(x, min, max);

            EditKey(index, e =>
            {
                e.FindPropertyRelative(KX).floatValue = x;
                e.FindPropertyRelative(KY).floatValue = y;
            });
        }

        void SetTangentMode(int index, TangentMode mode)
        {
            float tin, tout;
            graph.GetTangents(index, out tin, out tout);
            EditKey(index, e =>
            {
                if (mode == TangentMode.Free)
                {
                    // start from the shape the key currently has
                    e.FindPropertyRelative(KIn).floatValue = tin;
                    e.FindPropertyRelative(KOut).floatValue = tout;
                }
                e.FindPropertyRelative(KMode).enumValueIndex = (int)mode;
            });
        }

        void MoveTangent(int index, bool isOut, Vector2 dataPos)
        {
            GraphKey k = graph.GetKey(index);
            float dx = dataPos.x - k.x;
            float dy = dataPos.y - k.y;
            float minDx = 1e-4f * XSpan;
            if (isOut ? dx < minDx : dx > -minDx) return; // handle must stay on its own side

            float slope = Mathf.Clamp(dy / dx, -1e5f, 1e5f);
            EditKey(index, e => e.FindPropertyRelative(isOut ? KOut : KIn).floatValue = slope);
        }

        // =====================================================================
        // Input
        // =====================================================================

        void OnPointerDown(PointerDownEvent evt)
        {
            canvas.Focus();
            if (evt.button == 2) { BeginPan(evt); return; }
            if (evt.button != 0) return;
            Vector2 pos = evt.localPosition;

            if (ShowDrawn && selected >= 0 && selected < graph.KeyCount && IsKeyInDomain(selected))
            {
                Vector2 inPx, outPx;
                TangentHandles(selected, out inPx, out outPx);
                float r2 = TangentHitRadius * TangentHitRadius;
                if ((pos - outPx).sqrMagnitude <= r2) { BeginDrag(DragKind.OutTangent, evt); return; }
                if ((pos - inPx).sqrMagnitude <= r2) { BeginDrag(DragKind.InTangent, evt); return; }
            }

            int hit = ShowDrawn ? HitKey(pos) : -1;
            if (hit >= 0)
            {
                selected = hit;
                UpdateKeyRow();
                canvas.MarkDirtyRepaint();
                BeginDrag(DragKind.Key, evt);
                return;
            }

            if (ShowDrawn && evt.clickCount == 2 && PlotRect().Contains(pos))
            {
                Vector2 d = FromPixel(pos);
                AddKey(d.x, d.y);
                evt.StopPropagation();
                return;
            }

            // empty space: deselect, and dragging from here pans the view
            selected = -1;
            UpdateKeyRow();
            canvas.MarkDirtyRepaint();
            BeginPan(evt);
        }

        void BeginPan(PointerDownEvent evt)
        {
            drag = DragKind.Pan;
            panStartPos = evt.localPosition;
            panStartXMin = viewXMin;
            panStartXMax = viewXMax;
            panStartYMin = viewYMin;
            panStartYMax = viewYMax;
            canvas.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void BeginDrag(DragKind kind, PointerDownEvent evt)
        {
            drag = kind;
            Undo.IncrementCurrentGroup();
            dragUndoGroup = Undo.GetCurrentGroup();
            canvas.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            Vector2 pos = evt.localPosition;

            if (drag == DragKind.None)
            {
                UpdateHover(pos);
                return;
            }
            if (drag == DragKind.Pan)
            {
                if (canvas.HasPointerCapture(evt.pointerId)) Pan(pos);
                evt.StopPropagation();
                return;
            }
            if (!canvas.HasPointerCapture(evt.pointerId) || selected < 0 || selected >= graph.KeyCount) return;

            Vector2 data = FromPixel(pos);
            switch (drag)
            {
                case DragKind.Key:
                    MoveKey(selected, data.x, Mathf.Clamp(data.y, viewYMin, viewYMax));
                    break;
                case DragKind.InTangent:
                case DragKind.OutTangent:
                    // editing a tangent by hand turns the key into a Free key
                    if (graph.GetKey(selected).tangentMode != TangentMode.Free)
                        SetTangentMode(selected, TangentMode.Free);
                    MoveTangent(selected, drag == DragKind.OutTangent, data);
                    break;
            }
            evt.StopPropagation();
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (canvas.HasPointerCapture(evt.pointerId)) canvas.ReleasePointer(evt.pointerId);
            EndDrag();
        }

        void EndDrag()
        {
            if (drag == DragKind.None) return;
            bool wasPan = drag == DragKind.Pan;
            drag = DragKind.None;
            if (!wasPan) Undo.CollapseUndoOperations(dragUndoGroup); // one undo step per drag
        }

        void Pan(Vector2 pos)
        {
            Rect p = PlotRect();
            float dx = (pos.x - panStartPos.x) / p.width * (panStartXMax - panStartXMin);
            float dy = (pos.y - panStartPos.y) / p.height * (panStartYMax - panStartYMin);
            viewXMin = panStartXMin - dx;
            viewXMax = panStartXMax - dx;
            viewYMin = panStartYMin + dy;
            viewYMax = panStartYMax + dy;
            ViewChanged();
        }

        void OnWheel(WheelEvent evt)
        {
            // Ctrl/Cmd is required so the inspector can still scroll normally over the graph.
            if (!(evt.ctrlKey || evt.commandKey)) return;

            Rect p = PlotRect();
            Vector2 pos = evt.localMousePosition;
            if (!p.Contains(pos)) return;

            float factor = Mathf.Exp(evt.delta.y * 0.05f); // wheel down zooms out, up zooms in
            Vector2 anchor = FromPixel(pos);
            float fx = (pos.x - p.xMin) / p.width;
            float fy = (p.yMax - pos.y) / p.height;
            float newXSpan = Mathf.Clamp(XSpan * factor, 1e-4f, 1e7f);
            float newYSpan = Mathf.Clamp(YSpan * factor, 1e-4f, 1e7f);

            viewXMin = anchor.x - fx * newXSpan;
            viewXMax = viewXMin + newXSpan;
            viewYMin = anchor.y - fy * newYSpan;
            viewYMax = viewYMin + newYSpan;
            ViewChanged();
            evt.StopPropagation();
        }

        void ViewChanged()
        {
            UpdateViewFields();
            UpdateAxisLabels();
            canvas.MarkDirtyRepaint();
        }

        void OnKeyDown(KeyDownEvent evt)
        {
            if ((evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace) && selected >= 0)
            {
                DeleteKey(selected);
                evt.StopPropagation();
            }
        }

        void BuildMenu(ContextualMenuPopulateEvent evt)
        {
            if (!ShowDrawn) return;

            Vector2 pos = canvas.WorldToLocal(evt.mousePosition);
            int hit = HitKey(pos);

            if (hit >= 0)
            {
                selected = hit;
                UpdateKeyRow();
                canvas.MarkDirtyRepaint();

                foreach (TangentMode mode in new[] { TangentMode.Auto, TangentMode.Flat, TangentMode.Linear, TangentMode.Free })
                {
                    TangentMode m = mode;
                    evt.menu.AppendAction("Tangent/" + m,
                        a => SetTangentMode(hit, m),
                        a => graph.GetKey(hit).tangentMode == m ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
                }
                evt.menu.AppendSeparator();
                evt.menu.AppendAction("Delete Key", a => DeleteKey(hit));
            }
            else if (PlotRect().Contains(pos))
            {
                Vector2 d = FromPixel(pos);
                evt.menu.AppendAction("Add Key", a => AddKey(d.x, d.y));
            }
        }

        void UpdateHover(Vector2 pos)
        {
            if (!PlotRect().Contains(pos))
            {
                hoverLabel.text = "";
                return;
            }
            float x = FromPixel(pos).x;
            hoverLabel.text = "x = " + x.ToString("0.###") + "   y = " + graph.Evaluate(x).ToString("0.###");
        }

        // =====================================================================
        // Coordinates
        // =====================================================================

        Rect PlotRect()
        {
            Rect r = canvas.contentRect;
            return new Rect(
                MarginLeft,
                MarginTop,
                Mathf.Max(1f, r.width - MarginLeft - MarginRight),
                Mathf.Max(1f, r.height - MarginTop - MarginBottom));
        }

        float XSpan { get { return Mathf.Max(viewXMax - viewXMin, 1e-6f); } }
        float YSpan { get { return Mathf.Max(viewYMax - viewYMin, 1e-6f); } }

        Vector2 ToPixel(float x, float y)
        {
            Rect p = PlotRect();
            return new Vector2(
                p.xMin + (x - viewXMin) / XSpan * p.width,
                p.yMax - (y - viewYMin) / YSpan * p.height);
        }

        Vector2 FromPixel(Vector2 px)
        {
            Rect p = PlotRect();
            return new Vector2(
                viewXMin + (px.x - p.xMin) / p.width * XSpan,
                viewYMin + (p.yMax - px.y) / p.height * YSpan);
        }

        bool IsKeyInDomain(int i)
        {
            if (!graph.LimitDomain) return true;
            float x = graph.GetKey(i).x;
            return x >= graph.DomainMin && x <= graph.DomainMax;
        }

        int HitKey(Vector2 pos)
        {
            int best = -1;
            float bestDist = KeyHitRadius * KeyHitRadius;
            for (int i = 0; i < graph.KeyCount; i++)
            {
                if (!IsKeyInDomain(i)) continue;
                GraphKey k = graph.GetKey(i);
                float d = (ToPixel(k.x, k.y) - pos).sqrMagnitude;
                if (d < bestDist)
                {
                    best = i;
                    bestDist = d;
                }
            }
            return best;
        }

        void TangentHandles(int index, out Vector2 inPx, out Vector2 outPx)
        {
            GraphKey k = graph.GetKey(index);
            float tin, tout;
            graph.GetTangents(index, out tin, out tout);
            Vector2 c = ToPixel(k.x, k.y);
            inPx = c - TangentDirection(tin) * TangentLength;
            outPx = c + TangentDirection(tout) * TangentLength;
        }

        Vector2 TangentDirection(float slope)
        {
            Rect p = PlotRect();
            float pixelSlope = slope * (p.height / YSpan) / (p.width / XSpan);
            return new Vector2(1f, -pixelSlope).normalized;
        }

        // =====================================================================
        // View range / labels
        // =====================================================================

        void FitView()
        {
            float min = float.MaxValue;
            float max = float.MinValue;

            Action<float> include = v =>
            {
                if (!float.IsFinite(v)) return;
                if (v < min) min = v;
                if (v > max) max = v;
            };

            // X range to show: the domain, or (without a domain limit) the span of the keys plus some margin
            float fitX0 = graph.DomainMin;
            float fitX1 = graph.DomainMax;
            if (!graph.LimitDomain && graph.KeyCount >= 2)
            {
                fitX0 = graph.GetKey(0).x;
                fitX1 = graph.GetKey(graph.KeyCount - 1).x;
                float padX = (fitX1 - fitX0) * 0.1f;
                fitX0 -= padX;
                fitX1 += padX;
            }

            const int samples = 128;
            for (int i = 0; i <= samples; i++)
            {
                float x = Mathf.Lerp(fitX0, fitX1, i / (float)samples);
                include(graph.Evaluate(x));
                if (ShowExpression) include(graph.EvaluateExpression(x));
                if (ShowDrawn) include(graph.EvaluateDrawn(x));
            }
            if (ShowDrawn)
            {
                for (int i = 0; i < graph.KeyCount; i++)
                {
                    if (IsKeyInDomain(i)) include(graph.GetKey(i).y);
                }
            }
            include(0f);

            if (min > max) { min = -1f; max = 1f; }
            float span = max - min;
            if (span < 1e-4f) { min -= 1f; max += 1f; span = max - min; }

            float pad = span * 0.1f;
            viewYMin = min - pad;
            viewYMax = max + pad;

            viewXMin = fitX0;
            viewXMax = fitX1;
            if (viewXMax - viewXMin < 1e-4f)
            {
                viewXMin -= 0.5f;
                viewXMax += 0.5f;
            }
        }

        void UpdateViewFields()
        {
            viewXMinField.SetValueWithoutNotify(viewXMin);
            viewXMaxField.SetValueWithoutNotify(viewXMax);
            viewYMinField.SetValueWithoutNotify(viewYMin);
            viewYMaxField.SetValueWithoutNotify(viewYMax);
        }

        void UpdateKeyRow()
        {
            bool valid = ShowDrawn && selected >= 0 && selected < graph.KeyCount;
            keyRow.SetEnabled(valid);
            if (!valid) return;

            GraphKey k = graph.GetKey(selected);
            keyXField.SetValueWithoutNotify(k.x);
            keyYField.SetValueWithoutNotify(k.y);
            tangentField.SetValueWithoutNotify(k.tangentMode);
        }

        void UpdateLegend()
        {
            string text = "";
            if (ShowExpression) text += "<color=#66B3FF>\u25A0 Formula</color>   ";
            if (ShowDrawn) text += "<color=#80E680>\u25A0 Drawn</color>   ";
            if (ShowResult) text += "<color=#FFBF40>\u25A0 Result</color>";
            legendLabel.text = text;
        }

        void UpdateAxisLabels()
        {
            yMaxLabel.text = viewYMax.ToString("0.###");
            yMinLabel.text = viewYMin.ToString("0.###");
            xMinLabel.text = viewXMin.ToString("0.###");
            xMaxLabel.text = viewXMax.ToString("0.###");
        }

        void LayoutAxisLabels()
        {
            Rect p = PlotRect();

            yMaxLabel.style.left = 0;
            yMaxLabel.style.width = MarginLeft - 4;
            yMaxLabel.style.top = p.yMin - 7;

            yMinLabel.style.left = 0;
            yMinLabel.style.width = MarginLeft - 4;
            yMinLabel.style.top = p.yMax - 9;

            xMinLabel.style.left = p.xMin;
            xMinLabel.style.width = 80;
            xMinLabel.style.top = p.yMax + 3;

            xMaxLabel.style.left = p.xMax - 80;
            xMaxLabel.style.width = 80;
            xMaxLabel.style.top = p.yMax + 3;
        }

        // =====================================================================
        // Drawing
        // =====================================================================

        void OnGenerate(MeshGenerationContext ctx)
        {
            if (graph == null) return;
            Painter2D p = ctx.painter2D;
            Rect plot = PlotRect();
            if (plot.width <= 2f || plot.height <= 2f) return;

            // background: darker outside the domain, normal inside it
            if (graph.LimitDomain)
            {
                FillRect(p, plot, OutsideDomainColor);
                float domX0 = Mathf.Clamp(ToPixel(graph.DomainMin, 0f).x, plot.xMin, plot.xMax);
                float domX1 = Mathf.Clamp(ToPixel(graph.DomainMax, 0f).x, plot.xMin, plot.xMax);
                if (domX1 > domX0)
                    FillRect(p, new Rect(domX0, plot.yMin, domX1 - domX0, plot.height), BackgroundColor);
            }
            else
            {
                FillRect(p, plot, BackgroundColor);
            }

            // grid, anchored in data space so it moves with the view
            float stepX = NiceStep(XSpan / 5f);
            float stepY = NiceStep(YSpan / 5f);
            int guard = 0;
            for (float gx = Mathf.Ceil(viewXMin / stepX) * stepX; gx <= viewXMax && guard < 100; gx += stepX, guard++)
            {
                float px = ToPixel(gx, 0f).x;
                Line(p, GridColor, 1f, new Vector2(px, plot.yMin), new Vector2(px, plot.yMax));
            }
            guard = 0;
            for (float gy = Mathf.Ceil(viewYMin / stepY) * stepY; gy <= viewYMax && guard < 100; gy += stepY, guard++)
            {
                float py = ToPixel(0f, gy).y;
                Line(p, GridColor, 1f, new Vector2(plot.xMin, py), new Vector2(plot.xMax, py));
            }

            // zero axes
            if (viewYMin < 0f && viewYMax > 0f)
            {
                float y0 = ToPixel(0f, 0f).y;
                Line(p, AxisColor, 1f, new Vector2(plot.xMin, y0), new Vector2(plot.xMax, y0));
            }
            if (viewXMin < 0f && viewXMax > 0f)
            {
                float x0 = ToPixel(0f, 0f).x;
                Line(p, AxisColor, 1f, new Vector2(x0, plot.yMin), new Vector2(x0, plot.yMax));
            }

            // curves
            if (ShowExpression) DrawCurve(p, graph.EvaluateExpression, ExpressionColor, 1.5f, plot);
            if (ShowDrawn) DrawCurve(p, graph.EvaluateDrawn, DrawnColor, 1.5f, plot);
            if (ShowResult) DrawCurve(p, graph.Evaluate, ResultColor, 2.5f, plot);

            // border
            p.strokeColor = BorderColor;
            p.lineWidth = 1f;
            p.BeginPath();
            p.MoveTo(new Vector2(plot.xMin, plot.yMin));
            p.LineTo(new Vector2(plot.xMax, plot.yMin));
            p.LineTo(new Vector2(plot.xMax, plot.yMax));
            p.LineTo(new Vector2(plot.xMin, plot.yMax));
            p.ClosePath();
            p.Stroke();

            if (!ShowDrawn) return;

            // tangent handles of the selected key
            if (selected >= 0 && selected < graph.KeyCount && IsKeyInDomain(selected))
            {
                Vector2 inPx, outPx;
                TangentHandles(selected, out inPx, out outPx);
                GraphKey sk = graph.GetKey(selected);
                Vector2 c = ToPixel(sk.x, sk.y);
                Line(p, TangentColor, 1f, inPx, c);
                Line(p, TangentColor, 1f, c, outPx);
                Circle(p, inPx, 3f, TangentColor, TangentColor);
                Circle(p, outPx, 3f, TangentColor, TangentColor);
            }

            // keys
            for (int i = 0; i < graph.KeyCount; i++)
            {
                if (!IsKeyInDomain(i)) continue;
                GraphKey k = graph.GetKey(i);
                Vector2 c = ToPixel(k.x, k.y);
                if (c.y < plot.yMin - 6f || c.y > plot.yMax + 6f || c.x < plot.xMin - 6f || c.x > plot.xMax + 6f) continue;
                bool sel = i == selected;
                Circle(p, c, KeyRadius, sel ? SelectedColor : Color.white, new Color(0f, 0f, 0f, 0.8f));
            }
        }

        void DrawCurve(Painter2D p, Func<float, float> f, Color color, float width, Rect plot)
        {
            p.lineWidth = width;
            p.strokeColor = color;

            // only sample the part of the domain that is visible
            float xFrom = graph.LimitDomain ? Mathf.Max(graph.DomainMin, viewXMin) : viewXMin;
            float xTo = graph.LimitDomain ? Mathf.Min(graph.DomainMax, viewXMax) : viewXMax;
            if (xTo < xFrom) return;

            float visibleFraction = (xTo - xFrom) / XSpan;
            int samples = Mathf.Clamp((int)(plot.width * visibleFraction / 2f), 8, 600);
            bool pen = false;
            p.BeginPath();
            for (int i = 0; i <= samples; i++)
            {
                float x = Mathf.Lerp(xFrom, xTo, i / (float)samples);
                float y = f(x);
                if (!float.IsFinite(y))
                {
                    if (pen)
                    {
                        p.Stroke();
                        p.BeginPath();
                        pen = false;
                    }
                    continue;
                }

                Vector2 px = ToPixel(x, y);
                px.y = Mathf.Clamp(px.y, plot.yMin - 3f, plot.yMax + 3f);
                if (!pen) { p.MoveTo(px); pen = true; }
                else p.LineTo(px);
            }
            if (pen) p.Stroke();
        }

        /// <summary>Rounds a raw grid step to 1, 2 or 5 times a power of ten.</summary>
        static float NiceStep(float raw)
        {
            raw = Mathf.Max(raw, 1e-6f);
            float magnitude = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(raw)));
            float f = raw / magnitude;
            float nice = f < 1.5f ? 1f : (f < 3.5f ? 2f : (f < 7.5f ? 5f : 10f));
            return nice * magnitude;
        }

        static void FillRect(Painter2D p, Rect r, Color color)
        {
            p.fillColor = color;
            p.BeginPath();
            p.MoveTo(new Vector2(r.xMin, r.yMin));
            p.LineTo(new Vector2(r.xMax, r.yMin));
            p.LineTo(new Vector2(r.xMax, r.yMax));
            p.LineTo(new Vector2(r.xMin, r.yMax));
            p.ClosePath();
            p.Fill();
        }

        static void Line(Painter2D p, Color color, float width, Vector2 a, Vector2 b)
        {
            p.strokeColor = color;
            p.lineWidth = width;
            p.BeginPath();
            p.MoveTo(a);
            p.LineTo(b);
            p.Stroke();
        }

        static void Circle(Painter2D p, Vector2 center, float radius, Color fill, Color outline)
        {
            p.BeginPath();
            for (int i = 0; i < CircleSegments; i++)
            {
                float a = i * Mathf.PI * 2f / CircleSegments;
                Vector2 pt = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                if (i == 0) p.MoveTo(pt);
                else p.LineTo(pt);
            }
            p.ClosePath();
            p.fillColor = fill;
            p.Fill();
            p.strokeColor = outline;
            p.lineWidth = 1.2f;
            p.Stroke();
        }

        // =====================================================================
        // Small UI helpers
        // =====================================================================

        static VisualElement Row(params VisualElement[] children)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginTop = 2;
            foreach (var c in children) row.Add(c);
            return row;
        }

        static Label Caption(string text)
        {
            var l = new Label(text);
            l.style.width = 70;
            l.style.flexShrink = 0;
            return l;
        }

        static void Grow(VisualElement e)
        {
            e.style.flexGrow = 1;
            e.style.flexBasis = 0;
            e.style.minWidth = 0;
        }

        static Label MakeAxisLabel(TextAnchor align)
        {
            var l = new Label();
            l.pickingMode = PickingMode.Ignore;
            l.style.position = Position.Absolute;
            l.style.fontSize = 10;
            l.style.color = new Color(1f, 1f, 1f, 0.55f);
            l.style.unityTextAlign = align;
            l.style.marginLeft = 0;
            l.style.marginRight = 0;
            l.style.marginTop = 0;
            l.style.marginBottom = 0;
            l.style.paddingLeft = 0;
            l.style.paddingRight = 0;
            return l;
        }
    }
}
