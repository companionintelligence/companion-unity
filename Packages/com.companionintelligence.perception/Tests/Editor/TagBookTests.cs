// The tag book: every object of a scan, from vision tracks, Space Setup volumes and a person's hand. A person's label and
// a deletion are never undone by a later detection; a track whose hit falls inside a volume of its kind becomes that
// volume, with the measured size kept over the model's guess.

using System.Linq;
using Companion.Perception.Facts;
using Companion.Perception.Scene;
using Companion.Perception.Tagging;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Companion.Perception.Tests
{
    public class TagBookTests
    {
        private const string At = "2026-11-28T10:00:00.0000000Z";

        private static VisionSighting Sighting(double score, ObjectFacts facts = null, string description = null)
        {
            NormalizedBox.TryCreate(0.1, 0.2, 0.5, 0.6, out NormalizedBox box);
            return new VisionSighting
            {
                Score = score,
                Facts = facts,
                Description = description,
                ImageBox = box,
                FrameId = "kf-00001",
                AtMs = 1700000000000,
                CaptureIndex = 1,
                Placement = "scene-plane",
            };
        }

        private static OrientedBox Table => new OrientedBox(new Vec3(1, 0.4, 2), Quat.Identity, new Vec3(1.2, 0.8, 0.6));

        [Test]
        public void AVisionTrack_IsAnObject_WithTheModelsWordsAndFacts()
        {
            var book = new TagBook();
            TaggedObject chair = book.ObserveTrack(3, "chair", 0.7, new Vec3(1, 0, 1), new Vec3(0, 1, 0),
                                                   Sighting(0.7, new ObjectFacts { Colors = new[] { "red" } }, "red office chair"));
            Assert.AreEqual("track-3", chair.Key);
            Assert.AreEqual(ObjectOrigin.Vision, chair.Origin);
            Assert.AreEqual("chair", chair.Label);
            Assert.AreEqual("chair", chair.AiLabel);
            Assert.AreEqual(LabelSource.Vision, chair.LabelSource);
            Assert.AreEqual("red office chair", chair.Description);
            CollectionAssert.AreEqual(new[] { "red" }, chair.Facts.Facts.Colors);
            Assert.AreEqual(FactSource.Vision, chair.Facts.SourceOf("colors"));
            Assert.AreEqual("scene-plane", chair.Placement);
            Assert.AreEqual(1, chair.CaptureIndex);
            Assert.IsFalse(chair.ReviewedByUser);
            Assert.AreEqual(1, book.Listed().Count());
        }

        [Test]
        public void APersonsLabel_StaysThroughLaterDetections_AndTheAiLabelIsKept()
        {
            var book = new TagBook();
            book.ObserveTrack(1, "chair", 0.6, new Vec3(0, 0, 1), null, Sighting(0.6));
            Assert.IsTrue(book.Rename("track-1", "  stool ", At));
            book.ObserveTrack(1, "chair", 0.8, new Vec3(0.1, 0, 1), null, Sighting(0.9));
            book.TryGet("track-1", out TaggedObject item);
            Assert.AreEqual("stool", item.Label);
            Assert.AreEqual("chair", item.AiLabel);
            Assert.AreEqual(LabelSource.User, item.LabelSource);
            Assert.IsTrue(item.ReviewedByUser);
            Assert.AreEqual(0.1, item.Position.X, 1e-12, "the position still follows the track");
            Assert.AreEqual("relabel", book.Edits.Single().Action);
            Assert.AreEqual("chair", book.Edits.Single().Before);
            Assert.IsFalse(book.Rename("track-1", "   ", At), "an empty label is refused");
            Assert.IsFalse(book.Rename("track-9", "x", At), "an unknown object is refused");
        }

        [Test]
        public void Confirming_MakesTheLabelThePersons()
        {
            var book = new TagBook();
            book.ObserveTrack(1, "lamp", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.IsTrue(book.Confirm("track-1", At));
            book.ObserveTrack(1, "floor lamp", 0.9, Vec3.Zero, null, Sighting(0.9));
            book.TryGet("track-1", out TaggedObject item);
            Assert.AreEqual("lamp", item.Label, "a confirmed label is not replaced");
            Assert.AreEqual("floor lamp", item.AiLabel);
            Assert.AreEqual(LabelSource.User, item.LabelSource);
        }

        [Test]
        public void ADeletedObject_StaysDeleted_WhenSeenAgain()
        {
            var book = new TagBook();
            book.ObserveTrack(2, "bottle", 0.5, Vec3.Zero, null, Sighting(0.5));
            Assert.IsTrue(book.Delete("track-2", At));
            book.ObserveTrack(2, "bottle", 0.9, Vec3.Zero, null, Sighting(0.9));
            Assert.IsEmpty(book.Listed());
            Assert.IsFalse(book.Delete("track-2", At), "deleting twice changes nothing");
            Assert.IsFalse(book.Rename("track-2", "cup", At), "a deleted object cannot be renamed");
        }

        [Test]
        public void AMoreConfidentSighting_ReplacesTheModelsEarlierFacts()
        {
            var book = new TagBook();
            book.ObserveTrack(1, "sofa", 0.5, Vec3.Zero, null, Sighting(0.5, new ObjectFacts { Colors = new[] { "grey" }, MassG = 30000 }, "sofa"));
            book.ObserveTrack(1, "sofa", 0.8, Vec3.Zero, null, Sighting(0.4, new ObjectFacts { Colors = new[] { "blue" } }, "less sure"));
            book.TryGet("track-1", out TaggedObject item);
            CollectionAssert.AreEqual(new[] { "grey" }, item.Facts.Facts.Colors, "a less confident sighting fills gaps only");
            Assert.AreEqual("sofa", item.Description);
            book.ObserveTrack(1, "sofa", 0.9, Vec3.Zero, null, Sighting(0.95, new ObjectFacts { Colors = new[] { "green" } }, "green velvet sofa"));
            book.TryGet("track-1", out item);
            CollectionAssert.AreEqual(new[] { "green" }, item.Facts.Facts.Colors);
            Assert.AreEqual(30000.0, item.Facts.Facts.MassG, "what the new sighting did not say stays");
            Assert.AreEqual("green velvet sofa", item.Description);
        }

        [Test]
        public void AVolume_IsAnObject_WithItsMeasuredSizeAndCategory()
        {
            var book = new TagBook();
            TaggedObject table = book.SetVolume("v1", "table", "TABLE", Table, 1700000000000);
            Assert.AreEqual("volume-v1", table.Key);
            Assert.AreEqual(ObjectOrigin.Scene, table.Origin);
            Assert.AreEqual("table", table.Label);
            Assert.AreEqual(LabelSource.Scene, table.LabelSource);
            Assert.AreEqual("scene-volume", table.Placement);
            Assert.AreEqual("scene-volume", table.BoxBasis);
            Assert.AreEqual("v1", table.SceneObjectId);
            Assert.AreEqual(1200.0, table.Facts.Facts.LengthMm);
            Assert.AreEqual(600.0, table.Facts.Facts.WidthMm);
            Assert.AreEqual(800.0, table.Facts.Facts.HeightMm);
            Assert.AreEqual("furniture", table.Facts.Facts.Category);
            Assert.AreEqual(FactSource.Measured, table.Facts.SourceOf("category"));
            Assert.AreEqual(1.0, table.Confidence);
            Assert.AreEqual(0.8, table.PinPosition.Y, 1e-12, "its pin sits on its top");

            Assert.AreEqual("object", book.SetVolume("v2", "unknown", "OTHER", Table, 0).Label, "Meta's OTHER names nothing");
        }

        [Test]
        public void ATrackInsideAVolumeOfItsKind_IsAdopted_AndTheMeasurementWins()
        {
            var book = new TagBook();
            book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.ObserveTrack(5, "desk", 0.8, new Vec3(1.1, 0.8, 2.1), null,
                              Sighting(0.8, new ObjectFacts { LengthMm = 1500, Colors = new[] { "oak" }, Materials = new[] { "wood" } }, "a wooden desk"));
            Assert.AreEqual("v1", book.VolumeFor("desk", new Vec3(1.1, 0.8, 2.1), 0.15), "the top surface is inside the grown box");
            Assert.IsNull(book.VolumeFor("chair", new Vec3(1.1, 0.8, 2.1), 0.15), "another kind is not adopted");
            Assert.IsNull(book.VolumeFor("desk", new Vec3(3, 0.8, 2.1), 0.15), "nor a hit outside the box");

            Assert.IsTrue(book.Adopt(5, "v1"));
            Assert.IsFalse(book.Adopt(5, "v1"), "once only");
            Assert.AreEqual(1, book.Listed().Count(), "one table is one object");
            TaggedObject table = book.Listed().Single();
            Assert.AreEqual("volume-v1", table.Key);
            Assert.AreEqual("table", table.Label, "the scene's own label stays");
            Assert.AreEqual("desk", table.AiLabel);
            Assert.AreEqual(1200.0, table.Facts.Facts.LengthMm, "the measured length is kept over the model's guess");
            CollectionAssert.AreEqual(new[] { "oak" }, table.Facts.Facts.Colors, "the model's other facts come along");
            Assert.AreEqual("a wooden desk", table.Description);

            book.ObserveTrack(5, "desk", 0.9, new Vec3(1.1, 0.8, 2.1), null, Sighting(0.95, new ObjectFacts { Brand = "Ikea" }, "oak desk"));
            Assert.AreEqual("Ikea", table.Facts.Facts.Brand, "later sightings of the track teach the volume");
            Assert.AreEqual("oak desk", table.Description);

            book.RemoveVolume("v1");
            Assert.AreEqual("track-5", book.Listed().Single().Key, "when the volume goes, the track stands on its own again");
        }

        [Test]
        public void APersonsLabelOnATrack_MovesToTheVolume()
        {
            var book = new TagBook();
            book.SetVolume("v1", "sofa", "COUCH", Table, 0);
            book.ObserveTrack(1, "sofa", 0.7, new Vec3(1, 0.5, 2), null, Sighting(0.7));
            book.Rename("track-1", "grandma's sofa", At);
            Assert.IsTrue(book.Adopt(1, "v1"));
            TaggedObject sofa = book.Listed().Single();
            Assert.AreEqual("grandma's sofa", sofa.Label);
            Assert.AreEqual(LabelSource.User, sofa.LabelSource);
            Assert.IsTrue(sofa.ReviewedByUser);
        }

        [Test]
        public void APersonsTag_IsPlaced_Named_AndLogged()
        {
            var book = new TagBook();
            TaggedObject tag = book.AddUser("abc", "other", new Vec3(0.5, 0.9, 1.5), new Vec3(0, 1, 0), 1700000000000, At);
            Assert.AreEqual("user-abc", tag.Key);
            Assert.AreEqual(ObjectOrigin.User, tag.Origin);
            Assert.AreEqual(LabelSource.User, tag.LabelSource);
            Assert.AreEqual("manual", tag.Placement);
            Assert.IsTrue(tag.ReviewedByUser);
            Assert.IsNull(book.AddUser("abc", "x", Vec3.Zero, null, 0, At), "an id is used once");
            Assert.IsNull(book.AddUser("def", " ", Vec3.Zero, null, 0, At), "a tag needs a label");
            Assert.IsTrue(book.Rename("user-abc", "fire extinguisher", At));
            CollectionAssert.AreEqual(new[] { "add", "relabel" }, book.Edits.Select(e => e.Action));
            Assert.IsNull(tag.AiLabel, "no model ever saw it");
        }

        [Test]
        public void ANewSession_KeepsTheRoomsVolumes_AndDropsTheRest()
        {
            var book = new TagBook();
            book.SetVolume("v1", "bed", "BED", Table, 0);
            book.Rename("volume-v1", "guest bed", At);
            book.ObserveTrack(1, "lamp", 0.6, Vec3.Zero, null, Sighting(0.6));
            book.AddUser("u", "plant", Vec3.Zero, null, 0, At);
            Assert.AreEqual(3, book.Listed().Count());

            book.ClearSession();
            Assert.AreEqual("guest bed", book.Listed().Single().Label);
            Assert.AreEqual("volume-v1", book.Edits.Single().ObjectKey, "the volume's edit stays, the others go");
            Assert.IsFalse(book.TryGet("track-1", out _));
            TaggedObject again = book.ObserveTrack(1, "lamp", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.AreEqual("lamp", again.Label, "a track of the new session starts fresh");
        }

        [Test]
        public void ANewSession_KeepsWhatAVolumeLearnt_ButNotTheLastScansFrame()
        {
            var book = new TagBook();
            book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.ObserveTrack(5, "desk", 0.8, new Vec3(1.1, 0.8, 2.1), null, Sighting(0.8, new ObjectFacts { Colors = new[] { "oak" } }, "a wooden desk"));
            Assert.IsTrue(book.Adopt(5, "v1"));
            TaggedObject table = book.Listed().Single();
            Assert.AreEqual("kf-00001", table.FrameId);

            book.ClearSession();
            Assert.AreEqual("a wooden desk", table.Description, "what an adopted track taught the room's volume stays (by design)");
            CollectionAssert.AreEqual(new[] { "oak" }, table.Facts.Facts.Colors);
            Assert.IsNull(table.ImageBox, "but not the frame it was seen in: that names a frame of the last scan");
            Assert.IsNull(table.FrameId);
            Assert.IsNull(table.CaptureIndex);

            NormalizedBox.TryCreate(0.3, 0.3, 0.6, 0.7, out NormalizedBox box);
            book.ObserveTrack(1, "desk", 0.7, new Vec3(1.1, 0.8, 2.1), null,
                              new VisionSighting { Score = 0.7, ImageBox = box, FrameId = "kf-00003", CaptureIndex = 2, Placement = "scene-plane" });
            Assert.IsTrue(book.Adopt(1, "v1"));
            Assert.AreEqual("kf-00003", table.FrameId, "seen again, the volume takes the new scan's frame");
            Assert.AreEqual(2, table.CaptureIndex);
        }

        [Test]
        public void AWithdrawal_TakesWhatTheModelSaidOffTheVolumes_AndKeepsTheMeasurementAndThePersons()
        {
            var book = new TagBook();
            book.SetVolume("v1", "sofa", "COUCH", Table, 0);
            book.ObserveTrack(1, "couch", 0.8, new Vec3(1, 0.5, 2), null,
                              Sighting(0.8, new ObjectFacts { Name = "grey sofa", Colors = new[] { "grey" }, MassG = 40000, LengthMm = 2100 }, "grey fabric sofa"));
            Assert.IsTrue(book.Adopt(1, "v1"));
            Assert.IsTrue(book.Rename("volume-v1", "grandma's sofa", At));
            TaggedObject sofa = book.Listed().Single();
            sofa.Facts = sofa.Facts.MergedWith(SourcedFacts.Of(new ObjectFacts { Brand = "Ikea" }, FactSource.User), false);
            Assert.AreEqual("couch", sofa.AiLabel, "the adopted track's words are on the volume");
            Assert.AreEqual("grey fabric sofa", sofa.Description);
            Assert.AreEqual(40000.0, sofa.Facts.Facts.MassG);
            Assert.AreEqual(1, sofa.CaptureIndex);

            book.Withdraw();
            TaggedObject kept = book.Listed().Single();
            Assert.AreSame(sofa, kept, "the room's volume stays");
            Assert.AreEqual("grandma's sofa", kept.Label, "with the person's label");
            Assert.AreEqual(LabelSource.User, kept.LabelSource);
            Assert.IsNull(kept.AiLabel, "the model's label goes with the withdrawn frames");
            Assert.IsNull(kept.Description, "and its description");
            Assert.IsNull(kept.ImageBox, "and the frame it was seen in");
            Assert.IsNull(kept.FrameId);
            Assert.IsNull(kept.CaptureIndex);
            Assert.IsNull(kept.Facts.Facts.Name, "and its facts");
            Assert.IsNull(kept.Facts.Facts.Colors);
            Assert.IsNull(kept.Facts.Facts.MassG);
            Assert.AreEqual(1200.0, kept.Facts.Facts.LengthMm, "the measured size stays");
            Assert.AreEqual(FactSource.Measured, kept.Facts.SourceOf("lengthMm"));
            Assert.AreEqual("furniture", kept.Facts.Facts.Category, "and the scene's category");
            Assert.AreEqual("Ikea", kept.Facts.Facts.Brand, "and the person's fact");
            Assert.AreEqual(FactSource.User, kept.Facts.SourceOf("brand"));
            Assert.IsFalse(book.TryGet("track-1", out _), "the session's track goes, as at a new scan");
            Assert.AreEqual("volume-v1", book.Edits.Single().ObjectKey, "the person's edit of the volume stays");
        }

        [Test]
        public void TheScansOwnTags_ChangeOnlyWhileItRecords_AndSpaceSetupObjectsAtAnyTime()
        {
            var book = new TagBook();
            Assert.IsTrue(book.Recording, "a book on its own takes every change");
            book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.ObserveTrack(1, "chair", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.IsNotNull(book.AddUser("u1", "plant", Vec3.Zero, null, 0, At), "while the scan records");

            book.Recording = false; // Stop: the scan is built and uploaded from the book as it is now
            Assert.IsNull(book.AddUser("u2", "lamp", Vec3.Zero, null, 0, At), "a tag placed with no scan recording would be dropped unseen at the next Start");
            Assert.IsFalse(book.Rename("track-1", "stool", At), "a rename after Stop would never be uploaded");
            Assert.IsFalse(book.Confirm("track-1", At));
            Assert.IsFalse(book.Delete("user-u1", At));
            book.TryGet("track-1", out TaggedObject chair);
            book.TryGet("user-u1", out TaggedObject plant);
            Assert.IsFalse(book.CanEdit(chair));
            Assert.IsFalse(book.CanEdit(plant));
            Assert.AreEqual("chair", chair.Label, "the pin shows what was uploaded");
            Assert.IsFalse(plant.Deleted);
            Assert.AreEqual(1, book.Edits.Count, "only the tag placed while recording");

            book.TryGet("volume-v1", out TaggedObject table);
            Assert.IsTrue(book.CanEdit(table), "a Space Setup volume stays from scan to scan");
            Assert.IsTrue(book.Rename("volume-v1", "desk", At));
            book.ClearSession(); // the next Start
            book.Recording = true;
            Assert.AreEqual("desk", book.Listed().Single().Label, "so its change goes into the next scan");
            Assert.AreEqual("volume-v1", book.Edits.Single().ObjectKey);
            Assert.IsNotNull(book.AddUser("u3", "lamp", Vec3.Zero, null, 0, At), "recording again, tags are taken again");
        }

        [Test]
        public void AfterStop_TheScansTagsCanBeChanged_WhileTheScanCanBeSentAgain()
        {
            var book = new TagBook();
            book.ObserveTrack(1, "wall", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.IsNotNull(book.AddUser("u1", "plant", Vec3.Zero, null, 0, At));
            book.TryGet("track-1", out TaggedObject wall);
            book.TryGet("user-u1", out TaggedObject plant);

            book.Recording = false; // Stop
            Assert.IsFalse(book.CanEdit(wall), "a change now would never reach the server");
            book.Resavable = true; // the scan was uploaded and can be sent again with changes
            Assert.IsTrue(book.CanEdit(wall));
            Assert.IsTrue(book.CanEdit(plant));
            Assert.IsTrue(book.Rename("track-1", "monitor stand", At), "the type of a tag can be changed after Stop");
            Assert.AreEqual("monitor stand", wall.Label);
            Assert.AreEqual("wall", wall.AiLabel, "the model's word is kept beside the person's");
            Assert.IsTrue(book.Confirm("user-u1", At));
            Assert.IsTrue(book.Delete("user-u1", At));
            Assert.IsTrue(plant.Deleted);
            Assert.AreEqual(4, book.Edits.Count, "the tag placed while recording and each change after Stop are logged, to go into the scan's edits");
            Assert.AreEqual(new[] { "add", "relabel", "confirm", "delete" }, book.Edits.Select(e => e.Action).ToArray());
            Assert.IsNull(book.AddUser("u2", "lamp", Vec3.Zero, null, 0, At), "a new tag still needs a recording scan: it is placed with the camera");

            book.Resavable = false; // the next Start, or a withdrawal
            Assert.IsFalse(book.CanEdit(wall));
            Assert.IsFalse(book.Rename("track-1", "desk", At));
            Assert.AreEqual("monitor stand", wall.Label);
        }

        [Test]
        public void AMovedTag_StaysWhereThePersonPutIt_WhenTheModelSeesItAgain()
        {
            var book = new TagBook();
            VisionSighting first = Sighting(0.6);
            first.EstimatedBox = new OrientedBox(new Vec3(1, 0.4, 2), Quat.Identity, new Vec3(0.4, 0.8, 0.4));
            TaggedObject chair = book.ObserveTrack(1, "chair", 0.6, new Vec3(1, 0, 2), new Vec3(0, 1, 0), first);

            Assert.IsTrue(book.CanMove(chair));
            Assert.IsTrue(book.Move("track-1", new Vec3(2, 0, 3), new Vec3(0, 1, 0), At));
            Assert.AreEqual(new Vec3(2, 0, 3), chair.Position);
            Assert.AreEqual(new Vec3(2, 0.4, 3), chair.Box.Value.Center, "its box goes with it");
            Assert.AreEqual("manual", chair.Placement, "a person placed it");
            Assert.IsTrue(chair.Moved);
            Assert.IsTrue(chair.ReviewedByUser);
            Assert.AreEqual(LabelSource.Vision, chair.LabelSource, "moving says nothing about the label");
            Assert.AreEqual("chair", chair.Label);

            // The model sees it again, a little to the side, more surely and with a bigger box.
            VisionSighting later = Sighting(0.9, new ObjectFacts { Colors = new[] { "red" } });
            later.EstimatedBox = new OrientedBox(new Vec3(1.1, 0.5, 2), Quat.Identity, new Vec3(0.5, 0.9, 0.5));
            TaggedObject again = book.ObserveTrack(1, "chair", 0.9, new Vec3(1.1, 0, 2), new Vec3(0, 1, 0), later);
            Assert.AreSame(chair, again, "the same object: the track takes the sighting, so no second chair appears");
            Assert.AreEqual(1, book.Listed().Count());
            Assert.AreEqual(new Vec3(2, 0, 3), chair.Position, "a later sighting does not move it back");
            Assert.AreEqual("manual", chair.Placement);
            Assert.AreEqual(new Vec3(0.5, 0.9, 0.5), chair.Box.Value.Size, "the better box is taken");
            Assert.AreEqual(2.0, chair.Box.Value.Center.X, 1e-12, "at the person's place");
            Assert.AreEqual(3.0, chair.Box.Value.Center.Z, 1e-12);
            CollectionAssert.AreEqual(new[] { "red" }, chair.Facts.Facts.Colors, "and the model's words still come");

            TagEdit move = book.Edits.Single();
            Assert.AreEqual("move", move.Action);
            Assert.AreEqual("track-1", move.ObjectKey);
            Assert.AreEqual(new Vec3(1, 0, 2), move.From, "where the model had put it");
            Assert.AreEqual(new Vec3(2, 0, 3), move.To);
            Assert.AreEqual("chair", move.Before);
            Assert.AreEqual("chair", move.After);
        }

        [Test]
        public void OnlyTheScansOwnTagsMove_AndOnlyWhileItRecords()
        {
            var book = new TagBook();
            book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.ObserveTrack(1, "lamp", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.IsNotNull(book.AddUser("u1", "plant", new Vec3(0.5, 0, 1), null, 0, At));
            book.TryGet("volume-v1", out TaggedObject table);
            book.TryGet("user-u1", out TaggedObject plant);

            Assert.IsFalse(book.CanMove(table));
            Assert.IsFalse(book.Move("volume-v1", new Vec3(5, 0, 5), null, At), "Space Setup measured the table: it stays");
            Assert.AreEqual(Table.Center, table.Position);
            Assert.IsTrue(book.Move("user-u1", new Vec3(1, 0, 1), new Vec3(0, 0, -1), At), "a person's own tag moves");
            Assert.AreEqual(new Vec3(1, 0, 1), plant.Position);
            Assert.AreEqual(new Vec3(0, 0, -1), plant.Normal, "onto a wall, say");
            Assert.IsFalse(book.Move("track-1", new Vec3(double.NaN, 0, 0), null, At), "only to a real place");
            Assert.IsTrue(book.Delete("track-1", At));
            Assert.IsFalse(book.Move("track-1", new Vec3(1, 0, 1), null, At), "a deleted object is gone");
            Assert.IsFalse(book.Move("track-9", Vec3.Zero, null, At), "and an unknown one");
            Assert.IsFalse(book.Move(null, Vec3.Zero, null, At));

            book.Recording = false; // Stop
            book.Resavable = true;  // the scan was uploaded: its tags can still be renamed, and the scan sent again
            Assert.IsTrue(book.CanEdit(plant));
            Assert.IsFalse(book.CanMove(plant), "but a tag is moved with the camera, as one is added: only while the scan records");
            Assert.IsFalse(book.Move("user-u1", new Vec3(2, 0, 2), null, At));
            Assert.AreEqual(new Vec3(1, 0, 1), plant.Position);
            CollectionAssert.AreEqual(new[] { "add", "move", "delete" }, book.Edits.Select(e => e.Action));
        }

        [Test]
        public void AMovedTrack_IsNotAdoptedOntoAVolume()
        {
            var book = new TagBook();
            book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.ObserveTrack(5, "desk", 0.8, new Vec3(1.1, 0.8, 2.1), null, Sighting(0.8));
            Assert.IsTrue(book.Move("track-5", new Vec3(3, 0.8, 2.1), null, At));
            Assert.IsFalse(book.Adopt(5, "v1"), "the person put it elsewhere: it stays an object of its own");
            Assert.AreEqual(2, book.Listed().Count());
        }

        [Test]
        public void ANewSession_DropsTheMovedTags_WithTheirMoves()
        {
            var book = new TagBook();
            book.ObserveTrack(1, "lamp", 0.6, Vec3.Zero, null, Sighting(0.6));
            Assert.IsTrue(book.Move("track-1", new Vec3(1, 0, 1), null, At));
            book.ClearSession();
            Assert.IsEmpty(book.Edits);
            TaggedObject again = book.ObserveTrack(1, "lamp", 0.6, new Vec3(0.2, 0, 0), null, Sighting(0.6));
            Assert.IsFalse(again.Moved, "a track of the new session starts fresh");
            Assert.AreEqual(new Vec3(0.2, 0, 0), again.Position);
        }

        [Test]
        public void TheSummaryLine_HasTheLabelAndTheFacts()
        {
            var book = new TagBook();
            TaggedObject table = book.SetVolume("v1", "table", "TABLE", Table, 0);
            Assert.AreEqual("table · 1.2 × 0.6 × 0.8 m", TagBook.Summary(table), "metres once a side reaches one, as the editor's card");
        }

        // ── The tag sheet: Memory's fields and a person's own ────────────────────────────────────────────────────────

        [Test]
        public void APersonsFact_IsTheirs_Logged_AndALaterSightingLeavesIt()
        {
            var book = new TagBook();
            TaggedObject chair = book.ObserveTrack(3, "chair", 0.7, new Vec3(1, 0, 1), null, Sighting(0.7, new ObjectFacts { Colors = new[] { "red" } }));

            Assert.IsTrue(book.SetFacts(chair.Key, new ObjectFacts { Colors = new[] { "blue" } }, new[] { "colors" }, At));

            CollectionAssert.AreEqual(new[] { "blue" }, chair.Facts.Facts.Colors);
            Assert.AreEqual(FactSource.User, chair.Facts.SourceOf("colors"));
            Assert.IsTrue(chair.ReviewedByUser);
            Assert.AreEqual(LabelSource.Vision, chair.LabelSource, "a fact is not the label: the type stays the model's until the person picks one");
            TagEdit edit = book.Edits.Single();
            Assert.AreEqual("fact", edit.Action);
            Assert.AreEqual("colors", edit.Field);
            Assert.AreEqual("chair", edit.Before);
            Assert.AreEqual("chair", edit.After);
            Assert.IsTrue(JToken.DeepEquals(new JArray("red"), edit.ValueBefore));
            Assert.IsTrue(JToken.DeepEquals(new JArray("blue"), edit.ValueAfter));

            book.ObserveTrack(3, "chair", 0.9, new Vec3(1, 0, 1), null, Sighting(0.9, new ObjectFacts { Colors = new[] { "green" } }));
            CollectionAssert.AreEqual(new[] { "blue" }, chair.Facts.Facts.Colors, "a more confident sighting does not replace a person's value");

            Assert.IsFalse(book.SetFacts(chair.Key, new ObjectFacts { Colors = new[] { "blue" } }, new[] { "colors" }, At), "the same value again is no change");
            Assert.AreEqual(1, book.Edits.Count);
            Assert.IsFalse(book.SetFacts(chair.Key, new ObjectFacts(), new[] { "weight" }, At), "only Memory's facts are facts");
            Assert.AreEqual(1, book.Edits.Count);
        }

        [Test]
        public void AClearedFact_StaysEmpty_WhenTheModelSaysItAgain()
        {
            var book = new TagBook();
            TaggedObject lamp = book.ObserveTrack(4, "lamp", 0.6, new Vec3(0, 1, 2), null, Sighting(0.6, new ObjectFacts { Brand = "IKEA", MassG = 900 }));

            Assert.IsTrue(book.SetFacts(lamp.Key, null, new[] { "brand" }, At));

            Assert.IsNull(lamp.Facts.Facts.Brand);
            Assert.IsTrue(lamp.Facts.ClearedByUser("brand"));
            Assert.IsNull(book.Edits.Single().ValueAfter);
            Assert.AreEqual("IKEA", (string)book.Edits.Single().ValueBefore);
            book.ObserveTrack(4, "lamp", 0.95, new Vec3(0, 1, 2), null, Sighting(0.95, new ObjectFacts { Brand = "IKEA", MassG = 1100 }));
            Assert.IsNull(lamp.Facts.Facts.Brand, "the person said it has none");
            Assert.AreEqual(1100, lamp.Facts.Facts.MassG, "the rest still learn from better sightings");
            Assert.IsNull(lamp.Facts.SourcesJson()["brand"], "a cleared fact has no source to upload");
            Assert.IsFalse(book.SetFacts(lamp.Key, null, new[] { "brand" }, At), "clearing it again is no change");

            // A size is set as three facts at once; the ones nobody set and the person left empty are not changes.
            Assert.IsTrue(book.SetFacts(lamp.Key, new ObjectFacts { HeightMm = 1500 }, new[] { "lengthMm", "widthMm", "heightMm" }, At));
            Assert.AreEqual("heightMm", book.Edits.Last().Field);
            Assert.AreEqual(2, book.Edits.Count);
        }

        [Test]
        public void MemorysOtherFields_AreFacts_InMemorysNames()
        {
            var book = new TagBook();
            TaggedObject tv = book.ObserveTrack(5, "tv", 0.8, new Vec3(0, 1, 3), null, Sighting(0.8));
            var values = new ObjectFacts
            {
                PurchasePrice = 799.5, Currency = "EUR", Quantity = 2, AcquiredAt = "2024-05-01", AcquisitionMethod = "gift",
                AcquiredFrom = "Grandma", ManufacturedAt = "2023-01-15", ExpiresAt = "not a day",
            };

            Assert.IsTrue(book.SetFacts(tv.Key, values, new[] { "purchasePrice", "currency", "quantity", "acquiredAt", "acquisitionMethod", "acquiredFrom", "manufacturedAt", "expiresAt" }, At));

            JObject json = tv.Facts.Facts.ToJson();
            CollectionAssert.AreEqual(new[] { "currency", "purchasePrice", "quantity", "acquiredAt", "acquisitionMethod", "acquiredFrom", "manufacturedAt" },
                                      json.Properties().Select(p => p.Name), "in the keys' order; a day that is not one is no value");
            Assert.AreEqual(799.5, (double)json["purchasePrice"]);
            Assert.AreEqual(JTokenType.Integer, json["quantity"].Type);
            Assert.AreEqual(7, book.Edits.Count, "one edit per fact that changed: expiresAt had none and has none");
        }

        [Test]
        public void APersonsDescription_StaysThroughSightings_AndAWithdrawal()
        {
            var book = new TagBook();
            TaggedObject chair = book.ObserveTrack(3, "chair", 0.5, new Vec3(1, 0, 1), null, Sighting(0.5, null, "a chair"));
            Assert.IsTrue(book.SetDescription(chair.Key, "  Grandma's   reading chair ", At));
            Assert.AreEqual("Grandma's reading chair", chair.Description);
            book.ObserveTrack(3, "chair", 0.9, new Vec3(1, 0, 1), null, Sighting(0.9, null, "red office chair"));
            Assert.AreEqual("Grandma's reading chair", chair.Description, "later sightings leave a person's description");
            TagEdit edit = book.Edits.Last();
            Assert.AreEqual("fact", edit.Action);
            Assert.AreEqual("description", edit.Field);
            Assert.AreEqual("a chair", (string)edit.ValueBefore);
            Assert.IsFalse(book.SetDescription(chair.Key, "Grandma's reading chair", At), "no change");

            TaggedObject table = book.SetVolume("v1", "table", "TABLE", Table, 0);
            Assert.IsTrue(book.SetDescription(table.Key, "oak, from the flat in Leeds", At));
            book.Withdraw();
            Assert.AreEqual("oak, from the flat in Leeds", table.Description, "a withdrawal takes the model's words, not the person's");
        }

        [Test]
        public void OwnFields_AreAdded_Changed_AndRemoved_InTheOrderAdded()
        {
            var book = new TagBook();
            TaggedObject box = book.ObserveTrack(6, "box", 0.7, new Vec3(0, 0, 1), null, Sighting(0.7));

            Assert.IsTrue(book.SetField(box.Key, "Serial number", FieldType.Text, "AB-12", At));
            Assert.IsTrue(book.SetField(box.Key, "Fragile", FieldType.Boolean, true, At));
            Assert.IsTrue(book.SetField(box.Key, "shelf", FieldType.Integer, 3, At));
            Assert.IsTrue(book.SetField(box.Key, "Weight kg", FieldType.Number, 2.5, At));
            Assert.IsTrue(book.SetField(box.Key, "Packed", FieldType.Date, "2026-11-30", At));
            CollectionAssert.AreEqual(new[] { "Serial number", "Fragile", "shelf", "Weight kg", "Packed" }, box.Fields.Select(f => f.Key));
            Assert.AreEqual(3L, box.Fields[2].Value);
            Assert.IsTrue(box.ReviewedByUser);

            Assert.IsTrue(book.SetField(box.Key, "serial NUMBER", FieldType.Text, "AB-13", At), "the same name, case ignored, is the same field");
            Assert.AreEqual("serial NUMBER", box.Fields[0].Key, "in its place, with the new spelling");
            Assert.AreEqual("AB-13", box.Fields[0].Value);
            Assert.AreEqual(5, box.Fields.Count);
            Assert.IsFalse(book.SetField(box.Key, "Fragile", FieldType.Boolean, true, At), "no change");
            Assert.IsFalse(book.SetField(box.Key, "Brand", FieldType.Text, "Acme", At), "Memory's own fields are facts");
            Assert.IsFalse(book.SetField(box.Key, "Description", FieldType.Text, "a box", At));
            Assert.IsFalse(book.SetField(box.Key, "count", FieldType.Integer, 2.5, At), "a whole number is whole");
            Assert.IsFalse(book.SetField(box.Key, "Opened", FieldType.Date, "2026-13-01", At), "a day is a real day");
            Assert.IsFalse(book.SetField(box.Key, "  ", FieldType.Text, "x", At));
            Assert.IsFalse(book.SetField(box.Key, "Note", FieldType.Text, "   ", At), "empty text is no value");

            Assert.IsTrue(book.RemoveField(box.Key, "FRAGILE", At));
            CollectionAssert.AreEqual(new[] { "serial NUMBER", "shelf", "Weight kg", "Packed" }, box.Fields.Select(f => f.Key));
            TagEdit removed = book.Edits.Last();
            Assert.AreEqual("field", removed.Action);
            Assert.AreEqual("Fragile", removed.Field);
            Assert.AreEqual("boolean", removed.FieldTypeBefore);
            Assert.IsNull(removed.FieldTypeAfter);
            Assert.AreEqual(true, (bool)removed.ValueBefore);
            Assert.IsNull(removed.ValueAfter);
            Assert.IsFalse(book.RemoveField(box.Key, "Fragile", At), "it is gone");

            TagEdit changed = book.Edits[5];
            Assert.AreEqual("string", changed.FieldTypeBefore);
            Assert.AreEqual("string", changed.FieldTypeAfter);
            Assert.AreEqual("AB-12", (string)changed.ValueBefore);
        }

        [Test]
        public void FactsAndFields_ChangeOnlyWhenTheTagCanBeEdited()
        {
            var book = new TagBook();
            TaggedObject chair = book.ObserveTrack(3, "chair", 0.7, new Vec3(1, 0, 1), null, Sighting(0.7));
            TaggedObject table = book.SetVolume("v1", "table", "TABLE", Table, 0);
            book.Recording = false;

            Assert.IsFalse(book.SetFacts(chair.Key, new ObjectFacts { Brand = "x" }, new[] { "brand" }, At));
            Assert.IsFalse(book.SetDescription(chair.Key, "x", At));
            Assert.IsFalse(book.SetField(chair.Key, "Note", FieldType.Text, "x", At));
            Assert.IsTrue(book.SetField(table.Key, "Note", FieldType.Text, "x", At), "the room's volumes change at any time");
            Assert.IsTrue(book.SetFacts(table.Key, new ObjectFacts { Brand = "x" }, new[] { "brand" }, At));

            book.Resavable = true;
            Assert.IsTrue(book.SetField(chair.Key, "Note", FieldType.Text, "x", At), "and the scan's own while it can be sent again");
            book.Delete(chair.Key, At);
            Assert.IsFalse(book.SetField(chair.Key, "Note", FieldType.Text, "y", At), "not a deleted one");
        }

        [Test]
        public void AnAdoptedTrack_BringsItsFieldsAndItsPersonsDescription_ToTheVolume()
        {
            var book = new TagBook();
            TaggedObject table = book.SetVolume("v1", "table", "TABLE", Table, 0);
            TaggedObject track = book.ObserveTrack(8, "table", 0.8, new Vec3(1, 0.4, 2), null, Sighting(0.8, null, "wooden table"));
            book.SetField(track.Key, "Seats", FieldType.Integer, 6, At);
            book.SetDescription(track.Key, "the family table", At);
            book.SetField(table.Key, "Seats", FieldType.Integer, 4, At);

            Assert.IsTrue(book.Adopt(8, "v1"));

            Assert.AreEqual("the family table", table.Description);
            Assert.IsTrue(table.DescriptionByUser);
            Assert.AreEqual(4L, table.Fields.Single().Value, "the volume's own value of a field stays");
        }
    }
}
