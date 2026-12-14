using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// World-space QWERTY keyboard for annotation text.
///
/// It is built at runtime from quads and driven by the same right-hand ray that places
/// annotations, so it does not depend on an EventSystem, on a uGUI raycaster or on the
/// platform keyboard. That matters on Quest: Unity's TouchScreenKeyboard is hidden by the
/// Android GameActivity entry point, which is why the text box could get focus without the
/// system keyboard ever appearing.
///
/// Usage:
///   var kb = AnnotationKeyboard.Create(head, lineMaterial, font, keyColor, hoverColor, textColor, 0.5f, "");
///   kb.TextChanged += () => { ... kb.Text ... };
///   kb.Done += () => ...;
///   kb.Cancel += () => ...;
///   // every frame while it exists:
///   kb.UpdateHover(rayOrigin.position, rayOrigin.forward, out Vector3 hit);
///   if (triggerWasPressed) kb.PressHoveredKey();
/// </summary>
[DisallowMultipleComponent]
public class AnnotationKeyboard : MonoBehaviour
{
    public const int MaxTextLength = 240;

    public event Action TextChanged;
    public event Action Done;
    public event Action Cancel;

    public string Text { get; private set; } = string.Empty;
    public bool HasHover => hovered != null;

    private enum KeyKind { Character, Shift, Backspace, Space, Enter, Done, Cancel }

    private sealed class KeySpec
    {
        public readonly KeyKind kind;
        public readonly string value;
        public readonly float width;

        public KeySpec(KeyKind kind, string value, float width)
        {
            this.kind = kind;
            this.value = value;
            this.width = width;
        }
    }

    private sealed class Key
    {
        public KeyKind kind;
        public string value;
        public string label;
        public GameObject go;
        public MeshRenderer background;
        public TMP_Text text;
        public Color tint;
    }

    private readonly List<Key> keys = new List<Key>();
    private readonly Dictionary<Collider, Key> keyByCollider = new Dictionary<Collider, Key>();

    private Key hovered;
    private bool shift;
    private MaterialPropertyBlock propertyBlock;
    private Material keyboardMaterial;

    private Color keyColor;
    private Color hoverColor;
    private Color textColor;

    // ---------------------------------------------------------------- creation

    public static AnnotationKeyboard Create(
        Transform view,
        Material templateMaterial,
        TMP_FontAsset font,
        Color keyColor,
        Color hoverColor,
        Color textColor,
        float widthMeters,
        string initialText)
    {
        GameObject root = new GameObject("AnnotationKeyboard");
        AnnotationKeyboard keyboard = root.AddComponent<AnnotationKeyboard>();
        keyboard.Build(view, templateMaterial, font, keyColor, hoverColor, textColor, widthMeters);
        keyboard.SetText(initialText);
        return keyboard;
    }

    /// <summary>Put the panel in front of the viewer, slightly below eye level and tilted up.</summary>
    public void PlaceInFrontOf(Transform view)
    {
        if (view == null) return;

        Vector3 look = Vector3.ProjectOnPlane(view.forward, Vector3.up);
        if (look.sqrMagnitude < 0.0001f) look = view.forward;
        look.Normalize();

        transform.SetPositionAndRotation(
            view.position + look * 0.58f + Vector3.down * 0.20f,
            Quaternion.LookRotation(look, Vector3.up) * Quaternion.Euler(8f, 0f, 0f));
    }

    private void Build(
        Transform view,
        Material templateMaterial,
        TMP_FontAsset font,
        Color keyColor,
        Color hoverColor,
        Color textColor,
        float widthMeters)
    {
        this.keyColor = keyColor;
        this.hoverColor = hoverColor;
        this.textColor = textColor;

        propertyBlock = new MaterialPropertyBlock();

        if (font == null) font = TMP_Settings.defaultFontAsset;
        if (font == null)
            Debug.LogError("[Keyboard] No TMP font asset found. Assign one (or keep TMP Essential Resources imported).");

        keyboardMaterial = CreateMaterial(templateMaterial);
        Material material = keyboardMaterial;

        // 11.5 key widths is the widest row; the extra 1.1 leaves room for the gaps.
        float unit = Mathf.Max(0.02f, widthMeters / 12.6f);
        float gap = unit * 0.12f;
        float rowHeight = unit + gap;

        List<KeySpec[]> rows = BuildRows();
        int columns = 0;
        foreach (KeySpec[] row in rows)
        {
            float w = 0f;
            foreach (KeySpec spec in row) w += spec.width;
            if (w > columns) columns = Mathf.CeilToInt(w);
        }

        float panelWidth = columns * unit + (columns + 1) * gap;
        float panelHeight = rows.Count * rowHeight + gap * 2f;
        float maxRowWidth = 0f;
        foreach (KeySpec[] row in rows)
        {
            float w = 0f;
            foreach (KeySpec spec in row) w += spec.width;
            maxRowWidth = Mathf.Max(maxRowWidth, w * unit + (row.Length - 1) * gap);
        }
        panelWidth = Mathf.Max(panelWidth, maxRowWidth + gap * 3f);

        // Back panel (no collider: only the keys are interactive).
        CreateQuad("Panel", transform, new Vector3(0f, 0f, 0.008f),
            new Vector2(panelWidth, panelHeight), new Color(0.06f, 0.07f, 0.10f, 0.96f), material, null);

        float topY = panelHeight * 0.5f - gap;

        for (int r = 0; r < rows.Count; r++)
        {
            KeySpec[] row = rows[r];
            float rowWidth = 0f;
            foreach (KeySpec spec in row) rowWidth += spec.width * unit;
            rowWidth += (row.Length - 1) * gap;

            float x = -rowWidth * 0.5f;
            float y = topY - rowHeight * (r + 0.5f);

            foreach (KeySpec spec in row)
            {
                float w = spec.width * unit;
                Key key = CreateKey(spec, font, material, new Vector3(x + w * 0.5f, y, 0f), w, unit);
                keys.Add(key);
                x += w + gap;
            }
        }

        PlaceInFrontOf(view);

        Debug.Log($"[Keyboard] Panel {panelWidth:F2} m x {panelHeight:F2} m, key {unit * 100f:F1} cm, " +
                  $"letters ~{unit * 100f:F1} cm tall.");
    }

    private static List<KeySpec[]> BuildRows()
    {
        const KeyKind C = KeyKind.Character;
        List<KeySpec[]> rows = new List<KeySpec[]>();

        rows.Add(new[]
        {
            new KeySpec(C, "1", 1f), new KeySpec(C, "2", 1f), new KeySpec(C, "3", 1f), new KeySpec(C, "4", 1f),
            new KeySpec(C, "5", 1f), new KeySpec(C, "6", 1f), new KeySpec(C, "7", 1f), new KeySpec(C, "8", 1f),
            new KeySpec(C, "9", 1f), new KeySpec(C, "0", 1f)
        });

        rows.Add(new[]
        {
            new KeySpec(C, "q", 1f), new KeySpec(C, "w", 1f), new KeySpec(C, "e", 1f), new KeySpec(C, "r", 1f),
            new KeySpec(C, "t", 1f), new KeySpec(C, "y", 1f), new KeySpec(C, "u", 1f), new KeySpec(C, "i", 1f),
            new KeySpec(C, "o", 1f), new KeySpec(C, "p", 1f)
        });

        rows.Add(new[]
        {
            new KeySpec(C, "a", 1f), new KeySpec(C, "s", 1f), new KeySpec(C, "d", 1f), new KeySpec(C, "f", 1f),
            new KeySpec(C, "g", 1f), new KeySpec(C, "h", 1f), new KeySpec(C, "j", 1f), new KeySpec(C, "k", 1f),
            new KeySpec(C, "l", 1f), new KeySpec(KeyKind.Backspace, "", 1.4f)
        });

        rows.Add(new[]
        {
            new KeySpec(KeyKind.Shift, "", 1.5f),
            new KeySpec(C, "z", 1f), new KeySpec(C, "x", 1f), new KeySpec(C, "c", 1f), new KeySpec(C, "v", 1f),
            new KeySpec(C, "b", 1f), new KeySpec(C, "n", 1f), new KeySpec(C, "m", 1f),
            new KeySpec(C, ".", 1f), new KeySpec(C, ",", 1f), new KeySpec(C, "?", 1f)
        });

        rows.Add(new[]
        {
            new KeySpec(KeyKind.Space, " ", 4.6f),
            new KeySpec(C, "@", 1f), new KeySpec(C, ":", 1f), new KeySpec(C, "-", 1f),
            new KeySpec(KeyKind.Enter, "\n", 1.4f),
            new KeySpec(KeyKind.Done, "", 1.5f),
            new KeySpec(KeyKind.Cancel, "", 1f)
        });

        return rows;
    }

    private Key CreateKey(KeySpec spec, TMP_FontAsset font, Material material, Vector3 localPosition, float width, float height)
    {
        string label = LabelFor(spec);
        Key key = new Key
        {
            kind = spec.kind,
            value = spec.value,
            label = label
        };

        key.go = CreateQuad("Key_" + (label.Length > 0 ? label : spec.kind.ToString()),
            transform, localPosition, new Vector2(width, height), keyColor, material, key);
        key.background = key.go.GetComponent<MeshRenderer>();
        RegisterKey(key);

        // Labels use their own millimetre scale (0.001), so one label unit is one key
        // millimetre. Deriving the font size from the key keeps the letters as large as
        // the key allows, instead of a fixed size that looks tiny on a big panel.
        const float labelScale = 0.001f;
        float widthUnits = width / labelScale;
        float heightUnits = height / labelScale;
        float fontSize = Mathf.Min(heightUnits, widthUnits / Mathf.Max(1f, label.Length * 0.60f));

        // A TextMeshPro object needs a RectTransform, so create it with one from the start.
        GameObject textObject = new GameObject("Label", typeof(RectTransform));
        TextMeshPro tmp = textObject.AddComponent<TextMeshPro>();
        RectTransform rect = tmp.rectTransform;
        rect.SetParent(transform, false);
        rect.localPosition = localPosition + new Vector3(0f, 0f, -0.004f);
        rect.localRotation = Quaternion.identity;
        rect.localScale = Vector3.one * labelScale;
        rect.sizeDelta = new Vector2(widthUnits, heightUnits);
        if (font != null)
        {
            tmp.font = font;
            tmp.fontSharedMaterial = font.material;
        }
        tmp.fontSize = fontSize;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.color = textColor;
        tmp.text = label;

        key.text = tmp;

        if (key.background != null)
            key.background.gameObject.layer = gameObject.layer;
        textObject.layer = gameObject.layer;

        RefreshKeyColor(key);
        return key;
    }

    private static string LabelFor(KeySpec spec)
    {
        switch (spec.kind)
        {
            case KeyKind.Backspace: return "DEL";
            case KeyKind.Shift: return "SHIFT";
            case KeyKind.Space: return "SPACE";
            case KeyKind.Enter: return "ENTER";
            case KeyKind.Done: return "DONE";
            case KeyKind.Cancel: return "X";
            default: return spec.value.ToUpperInvariant();
        }
    }

    private Material CreateMaterial(Material template)
    {
        if (template != null)
            return new Material(template);

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("UI/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        return new Material(shader);
    }

    private static GameObject CreateQuad(
        string quadName,
        Transform parent,
        Vector3 localPosition,
        Vector2 size,
        Color color,
        Material material,
        Key owner)
    {
        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = quadName;
        quad.layer = parent.gameObject.layer;
        Destroy(quad.GetComponent<Collider>());
        quad.transform.SetParent(parent, false);
        quad.transform.localPosition = localPosition;
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale = new Vector3(size.x, size.y, 1f);

        MeshRenderer renderer = quad.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        MaterialPropertyBlock block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", color);
        block.SetColor("_Color", color);
        renderer.SetPropertyBlock(block);

        if (owner != null)
        {
            BoxCollider box = quad.AddComponent<BoxCollider>();
            box.size = new Vector3(1f, 1f, 0.02f);
            box.center = Vector3.zero;
        }

        return quad;
    }

    private void OnDestroy()
    {
        keys.Clear();
        keyByCollider.Clear();
        hovered = null;

        if (keyboardMaterial != null)
        {
            Destroy(keyboardMaterial);
            keyboardMaterial = null;
        }
    }

    // ---------------------------------------------------------------- input

    /// <summary>Updates the highlighted key. Returns true when the ray is over a key.</summary>
    public bool UpdateHover(Vector3 rayOrigin, Vector3 rayDirection, out Vector3 hitPoint)
    {
        Key key = RaycastKey(rayOrigin, rayDirection, out hitPoint);
        if (key != hovered)
        {
            Key previous = hovered;
            hovered = key;
            RefreshKeyColor(previous);
            RefreshKeyColor(hovered);
        }
        return hovered != null;
    }

    /// <summary>Activates the highlighted key (call on trigger press).</summary>
    public void PressHoveredKey()
    {
        if (hovered == null) return;

        Key key = hovered;
        switch (key.kind)
        {
            case KeyKind.Shift:
                shift = !shift;
                RefreshLabels();
                RefreshKeyColor(key);
                return;

            case KeyKind.Done:
                Done?.Invoke();
                return;

            case KeyKind.Cancel:
                Cancel?.Invoke();
                return;

            case KeyKind.Backspace:
                if (Text.Length > 0)
                    Text = Text.Substring(0, Text.Length - 1);
                break;

            case KeyKind.Enter:
                Append("\n");
                break;

            case KeyKind.Space:
                Append(" ");
                break;

            default:
                string value = shift ? key.value.ToUpperInvariant() : key.value;
                Append(value);
                // Like a phone keyboard: Shift applies to a single character.
                if (shift && key.value.Length == 1 && char.IsLetter(key.value[0]))
                {
                    shift = false;
                    RefreshLabels();
                }
                break;
        }

        TextChanged?.Invoke();
    }

    public void SetText(string value)
    {
        Text = value ?? string.Empty;
        if (Text.Length > MaxTextLength)
            Text = Text.Substring(0, MaxTextLength);
        TextChanged?.Invoke();
    }

    private void Append(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (Text.Length + value.Length > MaxTextLength) return;
        Text += value;
    }

    private void RefreshLabels()
    {
        foreach (Key key in keys)
        {
            if (key.kind != KeyKind.Character || key.text == null) continue;
            key.text.text = shift ? key.value.ToUpperInvariant() : key.value;
        }

        if (hovered != null)
            RefreshKeyColor(hovered);
    }

    private Key RaycastKey(Vector3 origin, Vector3 direction, out Vector3 hitPoint)
    {
        hitPoint = origin + direction * 1f;

        RaycastHit[] hits = Physics.RaycastAll(origin, direction, 5f, ~0, QueryTriggerInteraction.Ignore);
        if (hits.Length == 0) return null;

        Key best = null;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < hits.Length; i++)
        {
            if (hits[i].distance >= bestDistance) continue;
            if (!keyByCollider.TryGetValue(hits[i].collider, out Key key)) continue;

            best = key;
            bestDistance = hits[i].distance;
            hitPoint = hits[i].point;
        }

        return best;
    }

    private void RefreshKeyColor(Key key)
    {
        if (key == null || key.background == null) return;

        Color tint = key == hovered ? hoverColor : keyColor;

        if (key.kind == KeyKind.Done)
            tint = Color.Lerp(tint, new Color(0.25f, 0.85f, 0.45f, 1f), 0.65f);
        else if (key.kind == KeyKind.Cancel)
            tint = Color.Lerp(tint, new Color(0.90f, 0.35f, 0.35f, 1f), 0.65f);
        else if (key.kind == KeyKind.Shift && shift)
            tint = Color.Lerp(tint, new Color(0.35f, 0.62f, 1f, 1f), 0.5f);

        key.tint = tint;

        propertyBlock.Clear();
        propertyBlock.SetColor("_BaseColor", tint);
        propertyBlock.SetColor("_Color", tint);
        key.background.SetPropertyBlock(propertyBlock);
    }

    // Register the collider of a freshly created key.
    private void RegisterKey(Key key)
    {
        if (key?.go == null) return;

        // The primitive's MeshCollider is removed in CreateQuad; keep only the box we added.
        BoxCollider collider = key.go.GetComponent<BoxCollider>();
        if (collider != null) keyByCollider[collider] = key;
    }
}
