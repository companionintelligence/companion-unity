using System;
using System.Collections;
using System.Linq;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Facts;
using Companion.Perception.Tagging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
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
    /// system keyboard's text would. Like the other scene tests it runs on the input test fixture's own devices, so the
    /// Editor's input state is left as it was.
    /// </summary>
    public class ScanTagSheetTests : InputTestFixture
    {
        private ScreenTestSurface _surface;

        public override void TearDown()
        {
            ScanTestScene.Unload();
            WorldUi.ScreenForTests = null;
            _surface?.Release();
            _surface = null;
            base.TearDown();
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
        public IEnumerator TheType_IsChosenFromAGroupsChips_OrNamedWithOther_AndCancelLeavesOther()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            string tag = AddTag(app);
            TaggedObject item = Item(app, tag);
            app.ShowTagForTests(tag);
            yield return null;

            Press("Row type");
            Assert.AreEqual("TagType", app.Page);
            Assert.AreEqual("Furniture", app.Panel.Title.text, "the types open on the group of the tag's type: nobody picks it");
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Label chair").GetComponent<IconButton>().Tone, "the type stands out in its group");
            Assert.IsNotNull(ScanTestScene.FindButton("Label bookcase"), "the group's types are offered");
            Assert.IsNull(ScanTestScene.FindButton("Label monitor"), "and only its own");
            Assert.IsNull(ScanTestScene.FindButton("Group Decor"), "the groups wait for Back");

            Press("Back");
            Assert.AreEqual("TagType", app.Page);
            Assert.AreEqual("What is it?", app.Panel.Title.text, "Back goes from a group to all the groups");
            foreach (string group in new[] { "Architecture", "Furniture", "Decor", "Devices", "Appliances", "Stuff" })
            {
                Assert.IsNotNull(ScanTestScene.FindButton("Group " + group), group + " is offered");
            }
            Assert.IsNull(ScanTestScene.FindButton("Group Other"), "Other is the button that names any type");
            Assert.IsNull(ScanTestScene.FindButton("Label lamp"), "a group's types wait for their group");

            Press("Group Devices");
            Assert.IsNotNull(ScanTestScene.FindButton("Label monitor"), "a monitor is a device");
            Press("Back");
            Press("Group Decor");
            Press("Label lamp");
            Assert.AreEqual("lamp", item.Label);
            Assert.AreEqual("Tag", app.Page, "a chip sets the type and the sheet is back");
            Assert.AreEqual("Row type: Type = lamp", Row(app, "Row type"), "the sheet says the type; its group is only where the page finds it");

            Press("Row type");
            Assert.AreEqual("Decor", app.Panel.Title.text, "the type page opens on the new type's group");
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Label lamp").GetComponent<IconButton>().Tone);
            Press("Back");
            Press("Back");
            Assert.AreEqual("Tag", app.Page, "and Back from the groups is the sheet");

            Press("Row type");
            Press("Other");
            Assert.AreEqual("other", item.Label, "Other makes it other at once");
            Assert.AreEqual("Tag", app.Page);
            Assert.AreEqual("What is it? (optional)", app.KeyboardPromptForTests, "and the keyboard may name it");
            app.TypeForTests("hat stand");
            Assert.AreEqual("hat stand", item.Label, "a type of the person's own");
            Assert.AreEqual(LabelSource.User, item.LabelSource);
            Assert.AreEqual("Row type: Type = hat stand", Row(app, "Row type"));

            Press("Row type");
            Assert.AreEqual("What is it?", app.Panel.Title.text, "a type in no group opens on the groups");
            Press("Other");
            app.TypeForTests(null);
            Assert.AreEqual("other", item.Label, "cancelled, it stays other");
        }

        [UnityTest]
        public IEnumerator TheTypePage_OpensOnTheGroupOfTheTagsType_WhoeverGaveTheType()
        {
            yield return LoadPhone();
            ScanApp app = ScanTestScene.App();
            app.Pinner.Book.Recording = true;
            Vector3 at = CompanionRig.Instance.Head.position + new Vector3(-0.3f, -0.2f, 1.2f);
            TaggedObject fridge = app.Pinner.Book.ObserveTrack(7, "refrigerator", 0.9, new Vec3(at.x, at.y, at.z), null, null);
            Assert.AreEqual(LabelSource.Vision, fridge.LabelSource, "the vision model tagged it");
            app.ShowTagForTests(TagBook.TrackKey(7));
            yield return null;

            Assert.AreEqual("Row type: Type · AI = refrigerator", Row(app, "Row type"), "the sheet says the type, not its group");
            Assert.AreSame(UiIcons.Get(UiIcon.Fridge), app.Panel.TitleIcon.sprite, "the sheet's title shows the type's kind");
            // So does its pin's card, though the label there carries the model's confidence ("refrigerator 0.90").
            PinView pin = null;
            for (float until = Time.realtimeSinceStartup + 5f; pin == null && Time.realtimeSinceStartup < until;)
            {
                GameObject found = GameObject.Find("Pin " + TagBook.TrackKey(7));
                pin = found != null ? found.GetComponent<PinView>() : null;
                if (pin == null) yield return null;
            }
            Assert.IsNotNull(pin, "the vision model's object has a pin");
            Assert.AreEqual(UiIcon.Fridge, pin.IconShown, "the pin shows the object's kind, not a plain tag");
            Press("Row type");
            Assert.AreEqual("Appliances", app.Panel.Title.text, "a refrigerator's group follows from its type");
            Assert.AreEqual(ButtonTone.Primary, ScanTestScene.FindButton("Label refrigerator").GetComponent<IconButton>().Tone);
            Press("Back");
            Assert.AreEqual("What is it?", app.Panel.Title.text, "Back shows all the groups");
            Assert.AreEqual("refrigerator", fridge.Label, "looking changes nothing");
            Assert.AreEqual(LabelSource.Vision, fridge.LabelSource);

            // A detector's word for a type the table knows by another ("dining table" is a table) opens on that type's group.
            app.Pinner.Book.ObserveTrack(8, "dining table", 0.9, new Vec3(at.x + 0.6f, at.y, at.z), null, null);
            app.ShowTagForTests(TagBook.TrackKey(8));
            yield return null;
            Press("Row type");
            Assert.AreEqual("Furniture", app.Panel.Title.text);
            Assert.IsNotNull(ScanTestScene.FindButton("Label table"));

            // The page with the type opens, though it is the last of its group's types.
            string cable = AddTag(app, "cable", 0.3f);
            app.ShowTagForTests(cable);
            yield return null;
            Press("Row type");
            Assert.AreEqual("Stuff", app.Panel.Title.text);
            Button chip = ScanTestScene.FindButton("Label cable");
            Assert.IsNotNull(chip, "the tag's type is shown");
            Assert.AreEqual(ButtonTone.Primary, chip.GetComponent<IconButton>().Tone);
            Button previous = ScanTestScene.FindButton("Previous");
            if (previous != null) Assert.IsTrue(previous.IsInteractable(), "on the group's last page, when it has more than one");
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
