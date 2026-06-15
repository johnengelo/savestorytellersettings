using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaveStorytellerSettings
{
    public class SaveStorytellerSettingsMod : Mod
    {
        public static SaveStorytellerSettingsMod Instance { get; private set; }

        private Settings cachedSettings;

        // Loaded lazily, never in the constructor: a preset's Difficulty resolves Defs while
        // loading, and mod constructors run before the def database exists.
        public Settings settings => cachedSettings ?? (cachedSettings = GetSettings<Settings>());

        public SaveStorytellerSettingsMod(ModContentPack content) : base(content)
        {
            Instance = this;
            new Harmony("vc.savestorytellersettings").PatchAll(Assembly.GetExecutingAssembly());
        }

        public override string SettingsCategory() => "Save Storyteller Settings";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var listing = new Listing_Standard();
            listing.Begin(inRect);

            if (!settings.HasPresets)
            {
                listing.Label("No saved presets yet.\n\nStart a new game and open the storyteller-selection screen. " +
                              "Choose the \"Custom\" difficulty option, adjust the sliders, then use the \"Save preset…\" " +
                              "button in that panel to store a named preset. Use \"Load preset…\" to apply one later.");
                listing.End();
                return;
            }

            listing.Label("Saved presets (save and load them from the Custom difficulty panel on the storyteller screen):");
            listing.Gap(6f);

            DifficultyPreset toRename = null;
            DifficultyPreset toDelete = null;
            foreach (var preset in settings.presets)
            {
                var row = listing.GetRect(30f);
                Widgets.Label(new Rect(row.x, row.y + 5f, row.width - 220f, row.height), preset.name);
                if (Widgets.ButtonText(new Rect(row.xMax - 210f, row.y, 100f, 28f), "Rename"))
                    toRename = preset;
                if (Widgets.ButtonText(new Rect(row.xMax - 100f, row.y, 100f, 28f), "Delete"))
                    toDelete = preset;
                listing.Gap(2f);
            }

            listing.End();

            if (toRename != null) PresetActions.PromptRename(toRename);
            if (toDelete != null) PresetActions.ConfirmDelete(toDelete);
        }
    }

    public class DifficultyPreset : IExposable
    {
        public string name;
        public Difficulty difficulty;

        public DifficultyPreset() { }

        public DifficultyPreset(string name, Difficulty difficulty)
        {
            this.name = name;
            this.difficulty = difficulty;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref name, "name");
            Scribe_Deep.Look(ref difficulty, "difficulty");
        }
    }

    public class Settings : ModSettings
    {
        public List<DifficultyPreset> presets = new List<DifficultyPreset>();

        public bool HasPresets => presets.Count > 0;

        public DifficultyPreset Find(string name) =>
            presets.FirstOrDefault(p => string.Equals(p.name, name, StringComparison.OrdinalIgnoreCase));

        public void Add(string name, Difficulty values)
        {
            presets.Add(new DifficultyPreset(name, DifficultyTools.Clone(values)));
            Write();
        }

        public void Overwrite(DifficultyPreset preset, Difficulty values)
        {
            preset.difficulty = DifficultyTools.Clone(values);
            Write();
        }

        public bool TryRename(DifficultyPreset preset, string newName)
        {
            var existing = Find(newName);
            if (existing != null && existing != preset)
                return false;

            preset.name = newName;
            Write();
            return true;
        }

        public void Delete(DifficultyPreset preset)
        {
            presets.Remove(preset);
            Write();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref presets, "presets", LookMode.Deep);
            if (presets == null)
                presets = new List<DifficultyPreset>();
        }
    }

    public static class DifficultyTools
    {
        // Reflected once so new vanilla Difficulty fields are copied automatically.
        private static readonly FieldInfo[] InstanceFields =
            typeof(Difficulty).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public static Difficulty Clone(Difficulty source)
        {
            if (source == null)
                return null;

            var copy = new Difficulty();
            CopyInto(source, copy);
            return copy;
        }

        public static void CopyInto(Difficulty source, Difficulty dest)
        {
            if (source == null || dest == null)
                return;

            foreach (var field in InstanceFields)
                field.SetValue(dest, field.GetValue(source));
        }
    }

    public static class PresetActions
    {
        private static Settings Settings => SaveStorytellerSettingsMod.Instance.settings;

        public static void PromptRename(DifficultyPreset preset)
        {
            Find.WindowStack.Add(new Dialog_PresetName("Rename preset", preset.name, newName =>
            {
                if (!Settings.TryRename(preset, newName))
                    Messages.Message($"A preset named \"{newName}\" already exists.",
                        MessageTypeDefOf.RejectInput, historical: false);
            }));
        }

        public static void ConfirmDelete(DifficultyPreset preset)
        {
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                $"Delete preset \"{preset.name}\"?",
                () => Settings.Delete(preset),
                destructive: true));
        }
    }

    [HarmonyPatch(typeof(StorytellerUI), nameof(StorytellerUI.DrawStorytellerSelectionInterface))]
    public static class Patch_StorytellerUI_Buttons
    {
        // Argument index of "ref Difficulty difficultyValues" in the patched method.
        private const int DifficultyValuesArg = 3;

        // Insert the Save/Load buttons just after the vanilla "DifficultyReset" button, which
        // only draws when Custom difficulty is selected.
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);

            int anchor = codes.FindIndex(c => c.opcode == OpCodes.Ldstr && (c.operand as string) == "DifficultyReset");
            int branch = anchor < 0 ? -1
                : codes.FindIndex(anchor, c => c.opcode == OpCodes.Brfalse || c.opcode == OpCodes.Brfalse_S);
            if (branch < 0 || !(codes[branch].operand is Label endLabel))
            {
                Log.Error("[SaveStorytellerSettings] Reset-button anchor not found; Save/Load buttons not injected.");
                return codes;
            }

            int target = codes.FindIndex(branch, c => c.labels.Contains(endLabel));
            if (target < 0)
            {
                Log.Error("[SaveStorytellerSettings] Branch target not found; Save/Load buttons not injected.");
                return codes;
            }

            var listingLoad = codes[target]; // ldloc of the Listing_Standard; reused to feed our call

            var first = new CodeInstruction(listingLoad.opcode, listingLoad.operand);
            first.labels.AddRange(listingLoad.labels); // keep the reset-button branch landing here
            listingLoad.labels.Clear();

            codes.InsertRange(target, new[]
            {
                first,
                new CodeInstruction(OpCodes.Ldarg, DifficultyValuesArg),
                new CodeInstruction(OpCodes.Ldind_Ref),
                new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(Patch_StorytellerUI_Buttons), nameof(DrawSaveLoadButtons))),
            });
            return codes;
        }

        public static void DrawSaveLoadButtons(Listing_Standard listing, Difficulty difficultyValues)
        {
            if (listing == null || difficultyValues == null)
                return;

            listing.Gap(4f);
            var row = listing.GetRect(32f);
            const float gap = 8f;
            float width = (row.width - gap) / 2f;

            if (Widgets.ButtonText(new Rect(row.x, row.y, width, row.height), "Save preset…"))
                Find.WindowStack.Add(new Dialog_PresetList_Save(difficultyValues));
            if (Widgets.ButtonText(new Rect(row.x + width + gap, row.y, width, row.height), "Load preset…"))
                Find.WindowStack.Add(new Dialog_PresetList_Load(difficultyValues));
        }
    }

    // Right-click any Custom difficulty value to type it instead of dragging the slider.
    [HarmonyPatch]
    public static class Patch_StorytellerUI_EditableValues
    {
        private const string EditControlName = "SSS_ValueEdit";

        private static Rect lastLabelRect;
        private static float lastNumberX;
        private static int lastLabelId;
        private static int activeEditId;
        private static string editBuffer = string.Empty;
        private static bool focusPending;

        private static IEnumerable<MethodBase> TargetMethods() =>
            AccessTools.GetDeclaredMethods(typeof(StorytellerUI))
                .Where(m => m.Name == "DrawCustomDifficultySlider")
                .Cast<MethodBase>();

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var codes = new List<CodeInstruction>(instructions);

            var sliderMethod = AccessTools.Method(typeof(Listing_Standard), nameof(Listing_Standard.Slider),
                new[] { typeof(float), typeof(float), typeof(float) });
            int sliderIdx = codes.FindIndex(c => c.Calls(sliderMethod));
            if (sliderIdx < 0)
                return codes; // a delegating overload that draws nothing itself

            int styleIdx = Array.FindIndex(original.GetParameters(), p => p.ParameterType == typeof(ToStringStyle));
            if (styleIdx < 0)
                return codes;

            // Slider(num, min, max)  ->  EditableSlider(num, min, max, style)
            codes.Insert(sliderIdx, LoadArg(styleIdx));
            codes[sliderIdx + 1].opcode = OpCodes.Call;
            codes[sliderIdx + 1].operand =
                AccessTools.Method(typeof(Patch_StorytellerUI_EditableValues), nameof(EditableSlider));

            // The value label just before it -> CaptureLabel (records its rect for hit-testing).
            var labelMethod = AccessTools.Method(typeof(Listing_Standard), nameof(Listing_Standard.Label),
                new[] { typeof(TaggedString), typeof(float), typeof(string) });
            int labelIdx = codes.FindLastIndex(sliderIdx, c => c.Calls(labelMethod));
            if (labelIdx >= 0)
            {
                codes[labelIdx].opcode = OpCodes.Call;
                codes[labelIdx].operand =
                    AccessTools.Method(typeof(Patch_StorytellerUI_EditableValues), nameof(CaptureLabel));
            }

            return codes;
        }

        public static Rect CaptureLabel(Listing_Standard listing, TaggedString label, float maxHeight, string tooltip)
        {
            SplitLabel(label.ToString(), out string namePart, out string name);
            int id = name.GetHashCode();

            Text.Font = GameFont.Small;
            float nameWidth = Text.CalcSize(namePart).x;

            // While editing, draw only the "Name:" part so the field stands in for the number.
            Rect rect = listing.Label(activeEditId == id ? (TaggedString)namePart : label, maxHeight, tooltip);

            lastLabelRect = rect;
            lastLabelId = id;
            lastNumberX = rect.x + nameWidth + 4f;
            return rect;
        }

        public static float EditableSlider(Listing_Standard listing, float value, float min, float max, ToStringStyle style)
        {
            int id = lastLabelId;
            var e = Event.current;

            if (e.type == EventType.MouseDown && e.button == 1 && lastLabelRect.Contains(e.mousePosition))
            {
                activeEditId = id;
                editBuffer = ToDisplay(value, style);
                focusPending = true;
                e.Use();
            }

            if (activeEditId == id)
                value = DrawEditField(value, min, max, style);

            return listing.Slider(value, min, max);
        }

        private static float DrawEditField(float value, float min, float max, ToStringStyle style)
        {
            float h = Mathf.Min(lastLabelRect.height, 24f);
            float y = lastLabelRect.y + (lastLabelRect.height - h) / 2f;
            var minusRect = new Rect(lastNumberX, y, 22f, h);
            var fieldRect = new Rect(minusRect.xMax + 2f, y, 54f, h);
            var plusRect = new Rect(fieldRect.xMax + 2f, y, 22f, h);

            // Read keys before drawing the field, which may consume the event.
            var e = Event.current;
            bool enter = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            bool escape = e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape;
            bool overControls = minusRect.Contains(e.mousePosition)
                || fieldRect.Contains(e.mousePosition) || plusRect.Contains(e.mousePosition);
            bool clickAway = e.type == EventType.MouseDown && !overControls && !focusPending;

            if (Widgets.ButtonText(minusRect, "-"))
            {
                value = Step(value, min, max, style, -1);
                editBuffer = ToDisplay(value, style);
            }

            GUI.SetNextControlName(EditControlName);
            editBuffer = Widgets.TextField(fieldRect, editBuffer);
            if (focusPending)
            {
                GUI.FocusControl(EditControlName);
                if (e.type == EventType.Repaint)
                    focusPending = false;
            }

            if (Widgets.ButtonText(plusRect, "+"))
            {
                value = Step(value, min, max, style, 1);
                editBuffer = ToDisplay(value, style);
            }

            if (enter || clickAway)
            {
                value = Parse(value, min, max, style);
                activeEditId = 0;
                if (enter) e.Use();
            }
            else if (escape)
            {
                activeEditId = 0;
                e.Use();
            }

            return value;
        }

        // Percent sliders show e.g. "150%" for a stored 1.5, so the typed number is scaled by 100.
        private static string ToDisplay(float value, ToStringStyle style) =>
            (IsPercent(style) ? value * 100f : value).ToString("0.###");

        private static float Parse(float current, float min, float max, ToStringStyle style) =>
            float.TryParse(editBuffer, out float typed) ? ToNative(typed, min, max, style) : current;

        private static float Step(float value, float min, float max, ToStringStyle style, int dir)
        {
            float display = float.TryParse(editBuffer, out float typed)
                ? typed
                : (IsPercent(style) ? value * 100f : value);
            return ToNative(Mathf.Round(display) + dir, min, max, style);
        }

        private static float ToNative(float display, float min, float max, ToStringStyle style) =>
            Mathf.Clamp(IsPercent(style) ? display / 100f : display, min, max);

        private static bool IsPercent(ToStringStyle style) =>
            style == ToStringStyle.PercentZero || style == ToStringStyle.PercentOne;

        // Split "Name: value" -> namePart "Name: " (kept for layout), name "Name" (stable id).
        private static void SplitLabel(string text, out string namePart, out string name)
        {
            int i = text.LastIndexOf(": ", StringComparison.Ordinal);
            if (i >= 0)
            {
                namePart = text.Substring(0, i + 2);
                name = text.Substring(0, i);
            }
            else
            {
                namePart = text;
                name = text;
            }
        }

        private static CodeInstruction LoadArg(int index)
        {
            switch (index)
            {
                case 0: return new CodeInstruction(OpCodes.Ldarg_0);
                case 1: return new CodeInstruction(OpCodes.Ldarg_1);
                case 2: return new CodeInstruction(OpCodes.Ldarg_2);
                case 3: return new CodeInstruction(OpCodes.Ldarg_3);
                default: return new CodeInstruction(OpCodes.Ldarg_S, (byte)index);
            }
        }
    }

    // Searchable preset list with per-row Rename/Delete; the Save/Load screens subclass this.
    public abstract class Dialog_PresetList : Window
    {
        protected string interactButLabel = "Load";
        protected string deleteTip = "Delete this preset.";

        private readonly QuickSearchWidget search = new QuickSearchWidget();
        private Vector2 scrollPosition = Vector2.zero;
        private const float EntryHeight = 40f;

        public override Vector2 InitialSize => new Vector2(620f, 700f);

        protected virtual bool ShouldDoTypeInField => false;
        protected static Settings Settings => SaveStorytellerSettingsMod.Instance.settings;

        protected Dialog_PresetList()
        {
            doCloseButton = true;
            doCloseX = true;
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnAccept = false;
        }

        protected abstract void DoPresetInteraction(DifficultyPreset preset);

        protected virtual void DoTypeInField(Rect rect) { }

        public override void DoWindowContents(Rect inRect)
        {
            var presets = Settings.presets;

            Rect searchRect = inRect.LeftHalf();
            searchRect.height = 24f;
            search.OnGUI(searchRect);

            bool Matches(DifficultyPreset p) => search.filter.Matches(p.name ?? string.Empty);

            Rect outRect = inRect;
            outRect.yMin = searchRect.yMax + 10f;
            outRect.yMax -= Window.CloseButSize.y + 10f;
            if (ShouldDoTypeInField)
                outRect.yMax -= 53f;

            float rowWidth = inRect.width - 16f;
            var viewRect = new Rect(0f, 0f, rowWidth, presets.Count(Matches) * EntryHeight);

            DifficultyPreset toRename = null;
            DifficultyPreset toDelete = null;

            Widgets.BeginScrollView(outRect, ref scrollPosition, viewRect);
            float curY = 0f;
            int index = 0;
            foreach (var preset in presets)
            {
                if (!Matches(preset))
                    continue;

                var rowRect = new Rect(0f, curY, rowWidth, EntryHeight);
                if (index % 2 == 1)
                    Widgets.DrawAltRect(rowRect);

                Widgets.BeginGroup(rowRect);
                float vMargin = (EntryHeight - 36f) / 2f;

                var delRect = new Rect(rowRect.width - 36f, vMargin, 36f, 36f);
                if (Widgets.ButtonImage(delRect, TexButton.Delete, Color.white, GenUI.SubtleMouseoverColor))
                    toDelete = preset;
                TooltipHandler.TipRegion(delRect, deleteTip);

                var renameRect = new Rect(delRect.x - 40f, vMargin, 36f, 36f);
                if (Widgets.ButtonImage(renameRect, TexButton.Rename, Color.white, GenUI.SubtleMouseoverColor))
                    toRename = preset;
                TooltipHandler.TipRegion(renameRect, "Rename this preset.");

                Text.Font = GameFont.Small;
                var interactRect = new Rect(renameRect.x - 104f, vMargin, 100f, 36f);
                if (Widgets.ButtonText(interactRect, interactButLabel))
                    DoPresetInteraction(preset);

                GUI.color = new Color(1f, 1f, 0.6f);
                Text.Anchor = TextAnchor.MiddleLeft;
                var nameRect = new Rect(8f, 0f, interactRect.x - 12f, EntryHeight);
                Widgets.Label(nameRect, (preset.name ?? string.Empty).Truncate(nameRect.width * 1.8f));
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperLeft;

                Widgets.EndGroup();

                curY += EntryHeight;
                index++;
            }
            Widgets.EndScrollView();

            if (toRename != null) PresetActions.PromptRename(toRename);
            if (toDelete != null) PresetActions.ConfirmDelete(toDelete);

            if (ShouldDoTypeInField)
                DoTypeInField(inRect.TopPartPixels(inRect.height - Window.CloseButSize.y - 18f));
        }
    }

    public class Dialog_PresetList_Load : Dialog_PresetList
    {
        private readonly Difficulty target;

        public Dialog_PresetList_Load(Difficulty target)
        {
            this.target = target;
            interactButLabel = "Load";
        }

        protected override void DoPresetInteraction(DifficultyPreset preset)
        {
            DifficultyTools.CopyInto(preset.difficulty, target);
            Messages.Message($"Loaded preset \"{preset.name}\".", MessageTypeDefOf.TaskCompletion, historical: false);
            Close();
        }
    }

    public class Dialog_PresetList_Save : Dialog_PresetList
    {
        private readonly Difficulty source;
        private string typingName = string.Empty;
        private bool focusedNameArea;

        public Dialog_PresetList_Save(Difficulty source)
        {
            this.source = source;
            interactButLabel = "Overwrite";
        }

        protected override bool ShouldDoTypeInField => true;

        protected override void DoPresetInteraction(DifficultyPreset preset) => ConfirmOverwrite(preset);

        protected override void DoTypeInField(Rect rect)
        {
            Widgets.BeginGroup(rect);
            bool enterPressed = Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return;
            float y = rect.height - 35f;

            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.SetNextControlName("PresetNameField");
            typingName = Widgets.TextField(new Rect(5f, y, 400f, 35f), typingName);
            if (!focusedNameArea)
            {
                UI.FocusControl("PresetNameField", this);
                focusedNameArea = true;
            }

            if (Widgets.ButtonText(new Rect(420f, y, rect.width - 420f, 35f), "Save") || enterPressed)
                TrySaveNew();

            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.EndGroup();
        }

        private void TrySaveNew()
        {
            var name = typingName?.Trim();
            if (name.NullOrEmpty())
            {
                Messages.Message("Enter a name for the preset.", MessageTypeDefOf.RejectInput, historical: false);
                return;
            }

            var existing = Settings.Find(name);
            if (existing != null)
            {
                ConfirmOverwrite(existing);
                return;
            }

            Settings.Add(name, source);
            Messages.Message($"Saved preset \"{name}\".", MessageTypeDefOf.TaskCompletion, historical: false);
            Close();
        }

        private void ConfirmOverwrite(DifficultyPreset preset)
        {
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                $"Overwrite preset \"{preset.name}\" with the current settings?",
                () =>
                {
                    Settings.Overwrite(preset, source);
                    Messages.Message($"Updated preset \"{preset.name}\".", MessageTypeDefOf.TaskCompletion, historical: false);
                    Close();
                }));
        }
    }

    public class Dialog_PresetName : Window
    {
        private const string ControlName = "SaveStorytellerSettings_PresetName";

        private readonly string title;
        private readonly Action<string> onAccept;
        private string curName;
        private bool focusedYet;

        public override Vector2 InitialSize => new Vector2(400f, 170f);

        public Dialog_PresetName(string title, string initial, Action<string> onAccept)
        {
            this.title = title;
            this.onAccept = onAccept;
            curName = initial ?? string.Empty;
            forcePause = true;
            doCloseX = true;
            absorbInputAroundWindow = true;
            closeOnAccept = false;
            closeOnClickedOutside = true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 28f), title);

            GUI.SetNextControlName(ControlName);
            curName = Widgets.TextField(new Rect(0f, 32f, inRect.width, 32f), curName);
            if (!focusedYet)
            {
                UI.FocusControl(ControlName, this);
                focusedYet = true;
            }

            float buttonY = inRect.height - 35f;
            float halfWidth = inRect.width / 2f - 5f;
            if (Widgets.ButtonText(new Rect(0f, buttonY, halfWidth, 35f), "CancelButton".Translate()))
                Close();
            if (Widgets.ButtonText(new Rect(inRect.width - halfWidth, buttonY, halfWidth, 35f), "OK".Translate()))
                Accept();
        }

        public override void OnAcceptKeyPressed()
        {
            Accept();
            Event.current.Use();
        }

        private void Accept()
        {
            var trimmed = curName?.Trim();
            if (trimmed.NullOrEmpty())
            {
                Messages.Message("Enter a name for the preset.", MessageTypeDefOf.RejectInput, historical: false);
                return;
            }

            onAccept?.Invoke(trimmed);
            Close();
        }
    }
}
