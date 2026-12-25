using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Config;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Loadout
{
    /// <summary>
    /// Safe, vanilla-accurate helper for reading, clearing, and applying Passive Attribution
    /// across BookModel + PassiveModel originData/reservedData.
    ///
    /// Avoids three vanilla BookModel pitfalls:
    /// 1. GetEquipedBookList(origin: false) throws NullReferenceException when reservedData is null.
    /// 2. ReleaseAllEquipedPassiveBooks(origin: false) hardcodes origin=true internally, leaving
    ///    stale IDs in reservedData (which causes duplicate passive books and drops the bottom 2).
    /// 3. EquipGivePassiveBook() only links source books without calling ChangePassive() or
    ///    committing ApplyPassiveSuccession() on both the receiver AND source books.
    /// </summary>
    public static class PassiveSuccessionHelper
    {
        private const int EmptyPassiveSlotId = 9999999;
        private const int MaxPassiveSourceBooks = 4;

        /// <summary>
        /// Initializes reservedData on both the BookModel and all of its PassiveModels,
        /// mirroring UIPassiveSuccessionPopup.InitReservedData().
        /// </summary>
        public static void InitReservedDataForBook(BookModel book)
        {
            if (book == null) return;
            book.InitReservedDataForPassiveSuccession();
            var passives = book.GetPassiveModelList();
            if (passives == null) return;
            for (int i = 0; i < passives.Count; i++)
            {
                passives[i]?.InitReservedData();
            }
        }

        /// <summary>
        /// Safely returns the deduplicated list of passive source books equipped on <paramref name="book"/>.
        /// Set <paramref name="useReserved"/> to true ONLY when reading pending edits inside UIPassiveSuccessionPopup.
        /// </summary>
        public static List<BookModel> GetPassiveSourceBooks(BookModel book, bool useReserved = false)
        {
            var result = new List<BookModel>();
            if (book == null || BookInventoryModel.Instance == null) return result;

            var data = useReserved ? (book.reservedData ?? book.originData) : book.originData;
            var ids = data?.equipedBookIdListInPassive;
            if (ids == null || ids.Count == 0) return result;

            var seen = new HashSet<int>();
            for (int i = 0; i < ids.Count && result.Count < MaxPassiveSourceBooks; i++)
            {
                int instId = ids[i];
                if (!seen.Add(instId)) continue;
                var pBook = BookInventoryModel.Instance.GetBookByInstanceId(instId);
                if (pBook != null && !ReferenceEquals(pBook, book))
                {
                    result.Add(pBook);
                }
            }

            return result;
        }

        /// <summary>
        /// Captures the LorIds of all attributed (received) passives currently active on <paramref name="book"/>.
        /// Set <paramref name="useReserved"/> to true ONLY when capturing pending edits inside UIPassiveSuccessionPopup.
        /// </summary>
        public static List<LorIdDto> CaptureAttributedPassiveIds(BookModel book, bool useReserved = false)
        {
            var result = new List<LorIdDto>();
            if (book == null) return result;

            try
            {
                var models = book.GetPassiveModelList();
                if (models == null) return result;

                for (int i = 0; i < models.Count; i++)
                {
                    var pm = models[i];
                    if (pm == null) continue;

                    var data = useReserved ? (pm.reservedData ?? pm.originData) : pm.originData;
                    var cur = data?.currentpassive;
                    if (cur == null || cur.id == null || cur.id == LorId.None || cur.id == EmptyPassiveSlotId)
                    {
                        continue;
                    }

                    // Only capture passives received via attribution (not native passives of this book).
                    if (data.receivepassivebookId == pm.BookInstanceId)
                    {
                        continue;
                    }

                    result.Add(new LorIdDto
                    {
                        Id = cur.id.id,
                        PackageId = cur.id.packageId ?? ""
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CaptureAttributedPassiveIds warning: {ex.Message}");
            }

            return result;
        }

        /// <summary>
        /// Cleanly clears ALL passive source books and attributed passives from <paramref name="targetBook"/>,
        /// properly releasing both originData and reservedData on targetBook and every source book.
        /// Also repairs any corrupted duplicate entries in equipedBookIdListInPassive.
        /// </summary>
        public static void ClearAllPassives(BookModel targetBook)
        {
            if (targetBook == null) return;

            var touchedSourceBooks = new List<BookModel>();
            var seenIds = new HashSet<int>();

            CollectSourceBooksFromData(targetBook, targetBook.originData, touchedSourceBooks, seenIds);
            CollectSourceBooksFromData(targetBook, targetBook.reservedData, touchedSourceBooks, seenIds);

            InitReservedDataForBook(targetBook);
            for (int i = 0; i < touchedSourceBooks.Count; i++)
            {
                InitReservedDataForBook(touchedSourceBooks[i]);
            }

            // Unequip each source book in reservedData
            for (int i = 0; i < touchedSourceBooks.Count; i++)
            {
                var pBook = touchedSourceBooks[i];
                try
                {
                    targetBook.UnEquipGivePassiveBook(pBook, origin: false);
                }
                catch { }
            }

            // Guarantee no duplicate/orphaned instanceIds remain in reservedData
            if (targetBook.reservedData?.equipedBookIdListInPassive != null)
            {
                targetBook.reservedData.equipedBookIdListInPassive.Clear();
            }

            // Release any remaining received succession passive slots on targetBook
            var targetPassives = targetBook.GetPassiveModelList();
            if (targetPassives != null)
            {
                for (int i = 0; i < targetPassives.Count; i++)
                {
                    var pm = targetPassives[i];
                    if (pm != null && pm.IsReceivedSuccessionPassive)
                    {
                        try { targetBook.ReleasePassive(pm, origin: false); } catch { }
                    }
                }
            }

            // Commit reservedData -> originData on BOTH targetBook and all released source books
            targetBook.ApplyPassiveSuccession();
            for (int i = 0; i < touchedSourceBooks.Count; i++)
            {
                touchedSourceBooks[i].ApplyPassiveSuccession();
            }
        }

        /// <summary>
        /// Replaces <paramref name="targetBook"/>'s Passive Attribution with <paramref name="sourceBooks"/>
        /// and attributes the specific passives listed in <paramref name="attributedPassiveIds"/>,
        /// committing originData on targetBook and all affected source books.
        /// </summary>
        public static void ApplyPassives(
            BookModel targetBook,
            List<BookModel> sourceBooks,
            List<LorId> attributedPassiveIds)
        {
            if (targetBook == null) return;

            // 1. Clean slate (handles clearing previous links + repairing any duplicates)
            ClearAllPassives(targetBook);

            // 2. Deduplicate and cap sourceBooks at 4
            var cleanSources = new List<BookModel>();
            var seenSourceIds = new HashSet<int>();
            int targetInstId = UnitOwnershipService.GetBookInstanceId(targetBook);
            if (sourceBooks != null)
            {
                for (int i = 0; i < sourceBooks.Count && cleanSources.Count < MaxPassiveSourceBooks; i++)
                {
                    var pb = sourceBooks[i];
                    if (pb == null || ReferenceEquals(pb, targetBook)) continue;
                    int pbId = UnitOwnershipService.GetBookInstanceId(pb);
                    if (pbId == targetInstId || !seenSourceIds.Add(pbId)) continue;
                    cleanSources.Add(pb);
                }
            }

            if (cleanSources.Count == 0) return;

            // 3. If any source book is currently attributed to another Key Page, cleanly detach it first
            for (int i = 0; i < cleanSources.Count; i++)
            {
                var pBook = cleanSources[i];
                var prevHolder = pBook.GetGiveBookModel();
                if (prevHolder != null && !ReferenceEquals(prevHolder, targetBook))
                {
                    InitReservedDataForBook(prevHolder);
                    InitReservedDataForBook(pBook);
                    try { prevHolder.UnEquipGivePassiveBook(pBook, origin: false); } catch { }
                    prevHolder.ApplyPassiveSuccession();
                    pBook.ApplyPassiveSuccession();
                }
            }

            // 4. Initialize reservedData on targetBook and all source books
            InitReservedDataForBook(targetBook);
            for (int i = 0; i < cleanSources.Count; i++)
            {
                InitReservedDataForBook(cleanSources[i]);
            }

            // 5. Link source books into targetBook.reservedData
            var equippedSources = new List<BookModel>(cleanSources.Count);
            for (int i = 0; i < cleanSources.Count; i++)
            {
                if (targetBook.EquipGivePassiveBook(cleanSources[i]))
                {
                    equippedSources.Add(cleanSources[i]);
                }
            }

            // 6. Attribute individual passives from equippedSources into empty (9999999) slots on targetBook
            if (attributedPassiveIds != null && attributedPassiveIds.Count > 0 && equippedSources.Count > 0)
            {
                var targetPassives = targetBook.GetPassiveModelList();
                if (targetPassives != null)
                {
                    var activeIds = new HashSet<LorId>();
                    var emptySlots = new List<PassiveModel>();

                    for (int i = 0; i < targetPassives.Count; i++)
                    {
                        var pm = targetPassives[i];
                        var curId = pm?.reservedData?.currentpassive?.id;
                        if (curId == null) continue;
                        if (curId == EmptyPassiveSlotId)
                        {
                            emptySlots.Add(pm);
                        }
                        else if (curId != LorId.None)
                        {
                            activeIds.Add(curId);
                        }
                    }

                    int nextEmptyIdx = 0;
                    for (int i = 0; i < attributedPassiveIds.Count && nextEmptyIdx < emptySlots.Count; i++)
                    {
                        var desiredId = attributedPassiveIds[i];
                        if (desiredId == null || desiredId == LorId.None || desiredId == EmptyPassiveSlotId) continue;
                        if (activeIds.Contains(desiredId)) continue;

                        PassiveModel srcPm = FindAvailableSourcePassive(equippedSources, desiredId);
                        if (srcPm == null) continue;

                        targetBook.ChangePassive(emptySlots[nextEmptyIdx], srcPm);
                        activeIds.Add(desiredId);
                        nextEmptyIdx++;
                    }
                }
            }

            // 7. Commit reservedData -> originData on BOTH targetBook and every source book
            targetBook.ApplyPassiveSuccession();
            for (int i = 0; i < equippedSources.Count; i++)
            {
                equippedSources[i].ApplyPassiveSuccession();
            }

            // 8. Sort passives just like vanilla UIPassiveSuccessionPopup
            try { targetBook.SortPassive(null); } catch { }
        }

        public static List<LorId> ConvertDtosToLorIds(List<LorIdDto> dtos)
        {
            var result = new List<LorId>();
            if (dtos == null) return result;
            for (int i = 0; i < dtos.Count; i++)
            {
                var d = dtos[i];
                if (d == null) continue;
                result.Add(string.IsNullOrEmpty(d.PackageId) ? new LorId(d.Id) : new LorId(d.PackageId, d.Id));
            }
            return result;
        }

        public static List<LorId> ConvertParallelListsToLorIds(List<int> ids, List<string> packageIds)
        {
            var result = new List<LorId>();
            if (ids == null || packageIds == null) return result;
            int count = Math.Min(ids.Count, packageIds.Count);
            for (int i = 0; i < count; i++)
            {
                string pkg = packageIds[i];
                result.Add(string.IsNullOrEmpty(pkg) ? new LorId(ids[i]) : new LorId(pkg, ids[i]));
            }
            return result;
        }

        private static PassiveModel FindAvailableSourcePassive(List<BookModel> sources, LorId passiveId)
        {
            for (int b = 0; b < sources.Count; b++)
            {
                var pList = sources[b]?.GetPassiveModelList();
                if (pList == null) continue;
                for (int p = 0; p < pList.Count; p++)
                {
                    var pm = pList[p];
                    if (pm == null || pm.originpassive == null || pm.originpassive.id == null) continue;
                    if (pm.originpassive.id != passiveId) continue;
                    if (!pm.CanToGivePassive) continue;
                    return pm;
                }
            }
            return null;
        }

        private static void CollectSourceBooksFromData(
            BookModel targetBook,
            BookModel.BookEquipedBookSavedData data,
            List<BookModel> output,
            HashSet<int> seenIds)
        {
            var ids = data?.equipedBookIdListInPassive;
            if (ids == null || BookInventoryModel.Instance == null) return;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                if (!seenIds.Add(id)) continue;
                var pb = BookInventoryModel.Instance.GetBookByInstanceId(id);
                if (pb != null && !ReferenceEquals(pb, targetBook))
                {
                    output.Add(pb);
                }
            }
        }
    }
}
