using System;
using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception.Facts;
using Companion.Perception.Tagging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>
    /// A tag's sheet on a phone held upright (ScanApp.TagSheet.cs), its buttons pressed as a tap would (their click, so the
    /// layout does not matter here: the touch tests tap every one): the type is chosen from chips or named with Other, the
    /// name is a field of its own, a person's own fields are added, remembered on the device and offered on the next tag,
    /// a yes/no field flips with a tap, a field's × takes two taps, and numbers, colours and days are set without the
    /// keyboard. The keyboard is a stand-in (ScanApp.KeyboardStandInForTests): what a test types reaches the app as the
    /// system keyboard's text would.
    /// </summary>
    public class ScanTagSheetTests
    {
        private ScreenTestSurface _surface;

        [TearDown]
        public void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
        }

        private IEnumerator LoadPhone()
        {
            _surface = ScreenTestSurface.Phone(portrait: true);
            WorldUi.ScreenForTests = _surface;
            yield return ScanTestScene.Load(CompanionDevice.AndroidPhone);
            yield return ScanTestScene.WaitForButton("Settings");
            ScanTestScene.App().KeyboardStandInForTests = true;
        }

        private static string AddTag(ScanApp app, string label = "chair", float right = 0.3f)
        {
            app.Pinner.Book.Recording = true;
            string key = app.Pinner.AddManualTag(label, CompanionRig.Instance.Head.position + new Vector3(right, -0.2f, 1.2f), Vector3.up);
            Assert.IsNotNull(key, "the tag book took the tag");
            return key;
        }

        private static TaggedObject Item(ScanApp app, string key)
        {
            Assert.IsTrue(app.Pinner.Book.TryGet(key, out TaggedObject item));
            return item;
        }

        /// Presses a button of the page shown now, as a tap would.
        private static void Press(string name)
        {
            Button button = ScanTestScene.FindButton(name);
            Assert.IsNotNull(button, name + " is not shown");
            Assert.IsTrue(button.IsInteractable(), name + " cannot be pressed");
            button.onClick.Invoke();
        }

        private static string Row(ScanApp app, string name) => app.SheetRowsForTests().FirstOrDefault(r => r.StartsWith(name + ":"));

        [UnityTest]
        public IEnumerator TheSheet_ShowsTheType_AndMemorysNameColourAndSize_ThenAddField()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            app.ShowTagForTests(tag);
            yield return null;

            CollectionAssert.AreEqual(new[]
            {
                "Row type: Type = chair", "Row name: Name = Add", "Row colors: Colour = Add", "Row size: Size = Add", "Add field: + Add field = ",
            }, app.SheetRowsForTests());
            Assert.AreEqual("chair", app.Panel.Title.text, "a tag without a name is called by its type");
            Assert.That(app.Panel.CardHeight, Is.GreaterThan(0f).And.LessThanOrEqualTo(ScanApp.PhoneSheetHeight),
                        "on a phone the tag's pages are a sheet along the screen's lower edge");
            float sheet = app.Panel.CardHeight;
            app.ShowTagPageForTests(tag, "TagField", "massG");
            Assert.That(app.Panel.CardHeight, Is.GreaterThan(0f).And.LessThan(sheet),
                        "a page with one row of steppers is a lower sheet, so more of the camera view shows above it");
            app.ShowTagForTests(tag);
            Assert.AreEqual(sheet, app.Panel.CardHeight, "and the sheet is as high again when it comes back");
            app.ShowForTests("Settings");
            Assert.AreEqual(0f, app.Panel.CardHeight, "and every other page fills the screen");
        }

        [UnityTest]
        public IEnumerator TheType_IsChosenFromChips_OrNamedWithOther_AndCancelLeavesOther()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagForTests(tag);
            yield return null;

            Press("Row type");
            Assert.AreEqual("TagType", app.Page);
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Label chair").GetComponent<IconButton>().Tone, "the type now stands out");
            Assert.IsNotNull(ScanTestScene.FindButton("Label monitor"), "the vision model's nouns are offered");
            Press("Label lamp");
            Assert.AreEqual("lamp", item.Label);
            Assert.AreEqual("Tag", app.Page, "a chip sets the type and the sheet is back");

            Press("Row type");
            Press("Other");
            Assert.AreEqual("other", item.Label, "Other makes it other at once");
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual("What is it? (optional)", app.KeyboardPromptForTests, "and the keyboard may name it");
            app.TypeForTests("hat stand");
            Assert.AreEqual("hat stand", item.Label, "a type of the person's own");
            Assert.AreEqual(LabelSource.User, item.LabelSource);

            Press("Row type");
            Press("Other");
            app.TypeForTests(null);
            Assert.AreEqual("other", item.Label, "cancelled, it stays other");
        }

        [UnityTest]
        public IEnumerator TheName_IsAFieldOfItsOwn_NotTheType_AndEmptyingItClearsIt()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagForTests(tag);
            yield return null;

            Press("Row name");
            Assert.AreEqual("A name, such as Grandma's chair", app.KeyboardPromptForTests);
            app.TypeForTests("Grandma's chair");
            Assert.AreEqual("Grandma's chair", item.Facts.Facts.Name);
            Assert.AreEqual(FactSource.User, item.Facts.SourceOf("name"));
            Assert.AreEqual("chair", item.Label, "the name is not the type");
            Assert.AreEqual("Grandma's chair", app.Panel.Title.text, "a named tag is called by its name");
            StringAssert.StartsWith("Row name: Name = Grandma's chair", Row(app, "Row name"));
            CollectionAssert.DoesNotContain(app.FieldMemory.TextsFor("name", 6), "Grandma's chair", "a name is one object's: it is not offered again");

            Press("Row name");
            app.TypeForTests("");
            Assert.IsNull(item.Facts.Facts.Name, "an emptied name is cleared");
            Assert.AreEqual("chair", app.Panel.Title.text);
        }

        [UnityTest]
        public IEnumerator AnOwnField_IsNamedAndTyped_RememberedOnTheDevice_AndOfferedOnTheNextTag()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagForTests(tag);
            yield return null;

            Press("Add field");
            Assert.AreEqual("TagAdd", app.Page);
            Assert.IsNotNull(ScanTestScene.FindButton("Add brand"), "Memory's fields not yet set are offered");
            Press("OwnField");
            app.TypeForTests("Serial number");
            Assert.AreEqual("TagNewType", app.Page, "a new field asks what it holds");
            Press("Type string");
            Assert.AreEqual("Serial number", app.KeyboardPromptForTests, "a text never given before goes to the keyboard");
            app.TypeForTests("EC-4410");
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual(1, item.Fields.Count);
            Assert.AreEqual("Serial number", item.Fields[0].Key);
            Assert.AreEqual(FieldType.Text, item.Fields[0].Type);
            Assert.AreEqual("EC-4410", item.Fields[0].Value);
            StringAssert.StartsWith("Field Serial number: Serial number = EC-4410", Row(app, "Field Serial number"));
            TagEdit edit = app.Pinner.Book.Edits.Last();
            Assert.AreEqual("field", edit.Action);

            // Kept on the device (the settings store; PlayerPrefs on a device), and offered on the next chair first.
            StringAssert.Contains("Serial number", ScanTestScene.Settings.GetString(ScanApp.FieldMemoryKey));
            Assert.AreEqual(FieldType.Text, app.FieldMemory.TypeOf("serial number"));
            string next = AddTag(app, "chair", -0.3f);
            app.ShowTagPageForTests(next, "TagAdd");
            yield return null;
            Press("Own Serial number");
            Assert.AreEqual("TagField", app.Page, "a text given before is offered");
            Button recent = ScanTestScene.FindButton("Recent 0");
            Assert.IsNotNull(recent);
            Assert.AreEqual("EC-4410", recent.GetComponent<IconButton>().Label.text);

            // A name Memory has opens Memory's field, and "type" the types: the name and the type are not own fields.
            app.ShowTagPageForTests(next, "TagAdd");
            Press("OwnField");
            app.TypeForTests("Weight");
            Assert.AreEqual("TagField", app.Page);
            Assert.AreEqual("Weight", app.Panel.Title.text);
            app.ShowTagPageForTests(next, "TagAdd");
            Press("OwnField");
            app.TypeForTests("Type");
            Assert.AreEqual("TagType", app.Page);
        }

        [UnityTest]
        public IEnumerator AYesNoField_FlipsWithATap_AndAFieldsCross_TakesTwoTaps()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagPageForTests(tag, "TagNewType", "Reupholstered");
            yield return null;

            Press("Type boolean");
            Assert.AreEqual("Tag", app.Page, "a new yes/no field is yes, on the sheet");
            Assert.AreEqual(true, item.Fields[0].Value);
            StringAssert.StartsWith("Field Reupholstered: Reupholstered = Yes", Row(app, "Field Reupholstered"));
            Press("Field Reupholstered");
            Assert.AreEqual(false, item.Fields[0].Value, "a tap flips it");
            Assert.AreEqual("Tag", app.Page);

            Press("Remove Field Reupholstered");
            Assert.AreEqual(1, item.Fields.Count, "the first tap only asks");
            Assert.AreEqual(UiIcon.Delete, ScanTestScene.FindButton("Remove Field Reupholstered").GetComponent<IconButton>().IconId, "the cross is a bin now");
            Press("Remove Field Reupholstered");
            Assert.AreEqual(0, item.Fields.Count, "the second takes it away");
            Assert.IsNull(Row(app, "Field Reupholstered"));
        }

        [UnityTest]
        public IEnumerator ANumber_IsSteppedInItsUnit_AndSetWithDone()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagPageForTests(tag, "TagField", "massG");
            yield return null;

            Assert.AreEqual("Weight", app.Panel.Title.text);
            Press("StepUpBig");
            Press("StepUp");
            Press("StepUp");
            Press("StepUp");
            Press("StepDown");
            Assert.IsNull(item.Facts.Facts.MassG, "nothing is set before Done");
            Press("Done");
            Assert.AreEqual(1200.0, item.Facts.Facts.MassG.Value, 1e-9, "1.2 kg, in grams");
            Assert.AreEqual(FactSource.User, item.Facts.SourceOf("massG"));
            Assert.AreEqual("Tag", app.Page);
            StringAssert.StartsWith("Row massG: Weight = ", Row(app, "Row massG"));

            // The size's sides, in centimetres, from the size page.
            app.ShowTagPageForTests(tag, "TagField", "size");
            yield return null;
            Press("Side heightMm");
            Press("StepUpBig");
            Press("StepUpBig");
            Press("StepUp");
            Press("Done");
            Assert.AreEqual(210.0, item.Facts.Facts.NumberOf("heightMm").Value, 1e-9, "21 cm");
            Assert.AreEqual("TagField", app.Page, "back on the size page");
        }

        [UnityTest]
        public IEnumerator ColoursAreChips_TheFirstChosenFirst_AndADayIsSetWithoutTheKeyboard()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagPageForTests(tag, "TagField", "colors");
            yield return null;

            Press("Word red");
            Press("Word white");
            Press("Done");
            CollectionAssert.AreEqual(new[] { "red", "white" }, item.Facts.Facts.WordsOf("colors"));
            StringAssert.StartsWith("Row colors: Colour = red, white", Row(app, "Row colors"));

            app.ShowTagPageForTests(tag, "TagField", "acquiredAt");
            yield return null;
            Press("Yesterday");
            Assert.AreEqual(ObjectFacts.DateText(DateTime.Today.AddDays(-1)), item.Facts.Facts.TextOf("acquiredAt"));

            app.ShowTagPageForTests(tag, "TagField", "acquiredAt");
            yield return null;
            Press("YearDown");
            Press("Done");
            Assert.AreEqual(ObjectFacts.DateText(DateTime.Today.AddDays(-1).AddYears(-1)), item.Facts.Facts.TextOf("acquiredAt"), "a step from the day it had");

            // A choice is set with one tap; Clear empties a fact, and it stays empty.
            app.ShowTagPageForTests(tag, "TagField", "condition");
            yield return null;
            Press("Choice like_new");
            Assert.AreEqual("like_new", item.Facts.Facts.TextOf("condition"));
            app.ShowTagPageForTests(tag, "TagField", "condition");
            yield return null;
            Press("Clear");
            Assert.IsNull(item.Facts.Facts.TextOf("condition"));
            Assert.IsTrue(item.Facts.ClearedByUser("condition"));
        }
    }
}
