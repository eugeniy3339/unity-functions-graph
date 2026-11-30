# FunctionGraph

A small Unity tool for defining a function `y = f(x)` in the inspector and reading it from code with one call: `graph.Evaluate(x)`.

You can build the function by **typing a formula**, by **drawing a curve** (like Unity's `AnimationCurve`), or by **combining both**. The function can optionally be limited to a domain.

> **AI disclosure:** this project was created with the help of AI (Claude by Anthropic). Review the code and test it in your own project before relying on it.

---

## What is it useful for?

Anything where a value should change in a **non-linear** way:

- **Progression curves:** XP needed per level (`100 * x^1.5`), stat growth, skill costs, upgrade prices.
- **Difficulty scaling:** enemy health, damage or spawn rate as a function of wave number, time or player level.
- **Damage falloff:** damage versus distance, with a formula for the general shape and a drawn tweak for fine control.
- **Weapon feel:** recoil, spread or bloom over time, tuned by hand.
- **Economy balancing:** diminishing returns, soft caps, price curves.
- **Easing and animation:** motion, camera shake decay, fades, UI tweens.
- **Procedural variation:** `sin`-based oscillation with a hand-drawn offset on top.

Compared to a plain `AnimationCurve`, you can type an exact formula, mix a formula with a hand-drawn correction, limit the input range, and set keys by typing numbers.

---

## Features

- Serializable `FunctionGraph` class that works in any MonoBehaviour, ScriptableObject or nested serializable class.
- Typed formulas in `x`, parsed at runtime, so they work in builds too.
- Hand-drawn curve (cubic Hermite keys with Auto, Flat, Linear and Free tangents).
- Four combine modes: **Add**, **Multiply**, **Drawn only**, **Formula only**.
- Optional domain limit. With the limit on, `Evaluate` clamps `x` to the domain.
- UI Toolkit inspector with pan, zoom, key and tangent editing, numeric fields, and Undo/Redo support.

---

## Requirements

- Unity **2022.1 or newer** (the editor uses `Painter2D`).
- Unity **2022.2 or newer** is recommended, because the default inspector is UI Toolkit based there.

---

## Installation

1. Copy the `FunctionGraph` folder into your project's `Assets` folder.
2. Keep the folder structure as it is. The `Editor` folder must stay named `Editor` so its scripts are excluded from builds.

```
FunctionGraph/
├── Runtime/
│   ├── FunctionGraph.cs           the serializable class
│   ├── FunctionExpression.cs      formula parser
│   └── FunctionGraphExample.cs    optional demo (safe to delete)
└── Editor/
    ├── FunctionGraphDrawer.cs     hooks the editor into the inspector
    └── FunctionGraphView.cs       the graph editor UI
```

If your project uses Assembly Definitions, put `Runtime` and `Editor` into their own assemblies. The Editor assembly must reference the Runtime one and be restricted to the Editor platform.

---

## Quick start

Add a `FunctionGraph` field to any serializable context:

```csharp
using UnityEngine;
using FunctionGraphs;

public class LevelSystem : MonoBehaviour
{
    public FunctionGraph xpCurve;   // edit it in the inspector

    public int XpForLevel(int level)
    {
        return Mathf.RoundToInt(xpCurve.Evaluate(level));
    }
}
```

In the inspector:

1. Set the domain to `1` ... `100` (the level range).
2. Type `100 * x^1.5` into the `f(x) =` field and press Enter.
3. Optionally draw a correction on top (see [Combine modes](#combine-modes)).

It also works well in a ScriptableObject, so designers can share and reuse curves:

```csharp
[CreateAssetMenu(menuName = "Balance/Damage Falloff")]
public class DamageFalloff : ScriptableObject
{
    public FunctionGraph graph;
    public float DamageMultiplier(float distance) => graph.Evaluate(distance);
}
```

### Creating a graph from code

```csharp
// domain 1..100, formula only, no drawn keys
var g = new FunctionGraph(1f, 100f, CombineMode.ExpressionOnly, "100 * x^1.5", null);
float xp = g.Evaluate(10f);

// or build it step by step
var g2 = new FunctionGraph();
g2.SetDomain(0f, 10f);
g2.Mode = CombineMode.DrawnOnly;
g2.ClearKeys();
g2.AddKey(0f, 0f);
g2.AddKey(5f, 1f);
g2.AddKey(10f, 1.2f);
```

---

## Using the editor

### Fields

| Field | Meaning |
|---|---|
| `f(x) =` | Typed formula. Press Enter to apply. Errors are shown in red below the field. |
| `Combine` | How the formula and the drawn curve are merged (see below). |
| `Domain` | The checkbox turns the domain limit on or off. Min and max set the range. |
| `View X / View Y` | The visible area of the graph. `Fit` resets it to show everything. |
| `Key x / y` | Exact position and tangent mode of the selected key, and a delete button. |

### Combine modes

| Mode | Result |
|---|---|
| **Add** | `formula(x) + drawn(x)`: the drawn curve is an offset on top of the formula. |
| **Multiply** | `formula(x) * drawn(x)`: the drawn curve is a scale factor. |
| **Drawn only** | `drawn(x)`, the formula is ignored. |
| **Formula only** | `formula(x)`, the drawn curve is ignored. |

The graph shows the formula in blue, the drawn curve in green and the final result in orange.

New graphs start in **Add** mode with two keys at `y = 0`, so typing a formula shows exactly that formula until you draw something. In **Multiply** mode, a missing formula or missing keys count as `1`.

### Mouse and keyboard

| Action | How |
|---|---|
| Add a key | Double-click the graph, or right-click and choose **Add Key**. |
| Move a key | Drag it. Keys stay between their neighbours and inside the domain (if limited). |
| Edit a tangent | Select a key and drag one of its handles. The key becomes **Free**. |
| Tangent mode | Right-click a key, or use the dropdown in the key row (Auto, Flat, Linear, Free). |
| Delete a key | Select it and press Delete or Backspace, or use the right-click menu. |
| Pan the view | Drag empty space, or drag with the middle mouse button. |
| Zoom | Hold Ctrl (Cmd on Mac) and use the mouse wheel. |
| Read values | Hover the graph to see `x` and `y` of the result. |

Dragging a key or a tangent counts as one Undo step.

### Domain limit

- **On (default):** `Evaluate(x)` clamps `x` to `[DomainMin, DomainMax]`, so values outside the domain return the value at the nearest edge.
- **Off:** the domain is ignored and the function is defined for every `x`. The formula works everywhere. The drawn part stays flat before the first and after the last key.

---

## Formula syntax

The only variable is `x`.

| Category | Supported |
|---|---|
| Operators | `+ - * / % ^` (`^` is right-associative, unary minus works) |
| Implicit multiplication | `2x`, `3(x+1)`, `(x+1)(x-1)`, `2sin(x)` |
| Constants | `pi`, `tau`, `e` |
| One argument | `sin cos tan asin acos atan sinh cosh tanh sqrt cbrt abs floor ceil round sign exp ln log frac saturate` |
| Two arguments | `min max pow atan2 mod`, and `log(value, base)` |
| Three arguments | `clamp(v, lo, hi)`, `lerp(a, b, t)` |

Notes:

- Trigonometry uses **radians**. `log(v)` is base 10, `ln(v)` is the natural logarithm.
- `1/2x` is read as `(1/2) * x`.
- Names are case-insensitive.

Examples:

```
100 * x^1.5                      level progression
50 * (1 - exp(-x / 20))          saturating growth
clamp(1 - x / 30, 0.2, 1)        damage falloff with a minimum
sin(x * 2 * pi) * 0.5            oscillation
x*x*(3 - 2x)                      smoothstep-style easing on 0..1
```

---

## API reference

`namespace FunctionGraphs`

| Member | Description |
|---|---|
| `float Evaluate(float x)` | Final value. Clamps `x` to the domain if `LimitDomain` is on. |
| `float EvaluateExpression(float x)` | Formula part only (0 if there is no valid formula). Does not clamp. |
| `float EvaluateDrawn(float x)` | Drawn part only (0 if there are no keys). Does not clamp. |
| `bool LimitDomain { get; set; }` | Turns the domain limit on or off. |
| `float DomainMin, DomainMax` | Domain bounds. Change them with `SetDomain(min, max)`. |
| `CombineMode Mode { get; set; }` | `Add`, `Multiply`, `DrawnOnly`, `ExpressionOnly`. |
| `string Expression { get; set; }` | The formula text. Compiled lazily and cached. |
| `bool HasExpression` | True if the formula is non-empty and valid. |
| `string ExpressionError` | Parse error message, or `null`. |
| `int KeyCount`, `GraphKey GetKey(int i)` | Read the drawn keys. |
| `int AddKey(float x, float y, TangentMode mode = Auto)` | Adds a key in sorted position (replaces a key at the same x). |
| `void RemoveKeyAt(int i)`, `void ClearKeys()` | Remove keys. |
| `void GetTangents(int i, out float inT, out float outT)` | The tangents actually used for a key. |

You can also use `FunctionExpression.TryCompile(string, out FunctionExpression, out string error)` on its own if you only need the formula parser.

---

## Performance and limitations

- `Evaluate` is cheap. The formula is parsed once and cached until the text changes, so keep the same `FunctionGraph` instance instead of creating a new one every frame.
- Evaluation is not Burst or Jobs compatible. If you need that, sample the graph into a `float[]` or `NativeArray<float>` at startup and look values up from it.
- The only formula variable is `x`.
- The drawn curve uses cubic Hermite interpolation only. Auto tangents can overshoot slightly between keys.
- Typed formulas can produce `NaN` or infinity (for example `1/x` at `x = 0`). The editor skips those points when drawing, but your code should handle them if your formulas can produce them.

---

## License

MIT License. You may use, copy, modify and distribute this project, including in commercial work, as long as the copyright and license notice are kept.

```
MIT License

Copyright (c) [year] [your name]

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## Credits

Created with the help of AI (Claude by Anthropic).
