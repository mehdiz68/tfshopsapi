using System;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Mvc;
using Domain;
using Microsoft.AspNet.Identity;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    public sealed partial class AdminV1Controller
    {
        private static readonly string[] EditorialRoles = { "Admin", "Support", "SuperUser", "Designer" };

        private static bool EditorialType(int type) => type == 0 || type == 3 || type == 5 || type == 7;
        private static bool SystemPage(Content row) => row.IsDefault || row.IsAbout || row.IsContact || row.IsRegister || row.IsSuperDeal;
        private async Task<ApplicationUser> EditorialStaff(short? action = null)
        {
            var staff = await Staff();
            if (staff == null || !(await Users.GetRolesAsync(staff.Id)).Any(EditorialRoles.Contains) ||
                !ModulePermission.check(staff.Id, 4, action)) return null;
            return staff;
        }

        [HttpGet]
        public async Task<ActionResult> EditorialContent(int type, int? id = null, int page = 1, string q = null, bool? active = null, string sort = null, string category = null,
            int size = 25, short? language = null, bool? featured = null, bool? home = null,
            string insertedFrom = null, string insertedTo = null, string updatedFrom = null, string updatedTo = null)
        {
            Response.Cache.SetNoStore();
            var staff = await EditorialStaff();
            if (staff == null) return Fail(403);
            if (!ModelState.IsValid || !EditorialType(type) || id < 1 || page < 1 || page > 10000 || q?.Length > 120 || category?.Length > 300 ||
                !new[] { 10, 20, 25, 50, 100 }.Contains(size) ||
                !new[] { null, "", "updated", "views", "viewsAsc", "title", "titleDesc", "oldest", "duration", "durationDesc", "category", "categoryDesc", "home", "homeDesc", "active", "activeDesc" }.Contains(sort)) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var scope = uow.ContentRepository.GetQueryList().AsNoTracking().Where(x => x.ContentTypeId == type);
                if (id.HasValue)
                {
                    var item = scope.Where(x => x.Id == id).Select(x => new {
                        x.Id, x.Title, x.PageAddress, x.Descr, Summary = x.Abstract, Body = x.Data, x.LanguageId,
                        x.CatId, x.IsActive, x.DisplaySort, x.ReadMinuts, Duration = x.duration, x.StartDate,
                        x.Cover, CoverFile = x.attachment.FileName, x.BlogCover, BlogCoverFile = x.Blogattachment.FileName,
                        x.Video, VideoFile = x.VideoAttachment.FileName, x.Audio, AudioFile = x.AudioAttachment.FileName,
                        x.BlogMain, x.ChiefEditor, x.HasContact, x.Icon, x.IsDefault, x.IsAbout, x.IsContact, x.IsRegister, x.IsSuperDeal
                    }).SingleOrDefault();
                    if (item == null) return Fail(404);
                    var tags = uow.context.Tags.AsNoTracking().Where(x => x.Content.Any(c => c.Id == id))
                        .OrderBy(x => x.TagName).Select(x => new { x.Id, Title = x.TagName }).ToList();
                    var sources = uow.context.Sources.AsNoTracking().Where(x => x.ContentId == id)
                        .OrderBy(x => x.Id).Select(x => new { x.Id, x.Title, x.Link }).ToList();
                    var images = uow.context.OtherImages.AsNoTracking().Where(x => x.ContentId == id)
                        .OrderBy(x => x.DisplaySort).ThenBy(x => x.Id).Select(x => new { x.Id, x.Title, x.Cover, File = x.attachment.FileName }).ToList();
                    var products = uow.context.ContentProducts.AsNoTracking().Where(x => x.ContentId == id)
                        .OrderBy(x => x.Id).Select(x => new { Id = x.ProductId, x.Product.Title, Kind = (int)x.contentProductType }).ToList();
                    return Json(new { item, tags, sources, images, products, start = item.StartDate?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) }, JsonRequestBehavior.AllowGet);
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    q = q.Trim();
                    int matchId;
                    int.TryParse(q, out matchId);
                    scope = scope.Where(x => x.Id == matchId || x.Title.Contains(q) || x.PageAddress.Contains(q) || x.Abstract.Contains(q));
                }
                if (active.HasValue) scope = scope.Where(x => x.IsActive == active.Value);
                if (language.HasValue) scope = scope.Where(x => x.LanguageId == language);
                if (featured.HasValue) scope = scope.Where(x => x.ChiefEditor == featured.Value);
                if (home.HasValue) scope = scope.Where(x => x.BlogMain == home.Value);
                DateTime? from, to, editFrom, editTo;
                if (!ParseEditorialDay(insertedFrom, out from) || !ParseEditorialDay(insertedTo, out to) ||
                    !ParseEditorialDay(updatedFrom, out editFrom) || !ParseEditorialDay(updatedTo, out editTo) || from > to || editFrom > editTo) return Fail(400);
                if (from.HasValue) scope = scope.Where(x => x.InsertDate >= from);
                if (to.HasValue) { var end = to.Value.AddDays(1); scope = scope.Where(x => x.InsertDate < end); }
                if (editFrom.HasValue) scope = scope.Where(x => x.UpdateDate >= editFrom);
                if (editTo.HasValue) { var end = editTo.Value.AddDays(1); scope = scope.Where(x => x.UpdateDate < end); }
                var categories = uow.CategoryRepository.GetQueryList().AsNoTracking().Where(x => x.ContentTypeId == type)
                    .OrderBy(x => x.Sort).ThenBy(x => x.Title).Select(x => new { x.Id, x.Title, ParentId = x.ParrentId }).ToList();
                if (!string.IsNullOrEmpty(category))
                {
                    var requested = category.Split(',');
                    if (requested.Length > 25) return Fail(400);
                    var selected = new System.Collections.Generic.HashSet<int>();
                    foreach (var value in requested)
                    {
                        int categoryId;
                        if (!int.TryParse(value, out categoryId) || !categories.Any(x => x.Id == categoryId)) return Fail(400);
                        selected.Add(categoryId);
                    }
                    var children = categories.Where(x => x.ParentId.HasValue).ToLookup(x => x.ParentId.Value);
                    var queue = new System.Collections.Generic.Queue<int>(selected);
                    while (queue.Count > 0)
                    {
                        foreach (var child in children[queue.Dequeue()])
                            if (selected.Add(child.Id)) queue.Enqueue(child.Id);
                    }
                    var ids = selected.ToArray();
                    scope = scope.Where(x => x.CatId.HasValue && ids.Contains(x.CatId.Value));
                }
                var ordered = sort == "updated" ? scope.OrderByDescending(x => x.UpdateDate ?? x.InsertDate)
                    : sort == "views" ? scope.OrderByDescending(x => x.Visits)
                    : sort == "viewsAsc" ? scope.OrderBy(x => x.Visits)
                    : sort == "duration" ? scope.OrderBy(x => x.duration)
                    : sort == "durationDesc" ? scope.OrderByDescending(x => x.duration)
                    : sort == "category" ? scope.OrderBy(x => x.Category.Title)
                    : sort == "categoryDesc" ? scope.OrderByDescending(x => x.Category.Title)
                    : sort == "home" ? scope.OrderBy(x => x.BlogMain)
                    : sort == "homeDesc" ? scope.OrderByDescending(x => x.BlogMain)
                    : sort == "active" ? scope.OrderBy(x => x.IsActive)
                    : sort == "activeDesc" ? scope.OrderByDescending(x => x.IsActive)
                    : sort == "titleDesc" ? scope.OrderByDescending(x => x.Title)
                    : sort == "title" ? scope.OrderBy(x => x.Title)
                    : sort == "oldest" ? scope.OrderBy(x => x.InsertDate)
                    : type == 3 ? scope.OrderByDescending(x => x.InsertDate) : scope.OrderByDescending(x => x.Id);

                var pageRows = ordered.ThenByDescending(x => x.Id).Skip((page - 1) * size).Take(size + 1).Select(x => new {
                    x.Id, x.Title, x.IsActive, x.DisplaySort, x.StartDate, x.InsertDate, x.PageAddress, Category = x.Category.Title,
                    x.Visits, Duration = x.duration, x.BlogMain, x.ChiefEditor, x.LanguageId, x.UpdateDate,
                    MediaPlays = type == 5 ? (int?)x.VideoAttachment.visits : type == 7 ? (int?)x.AudioAttachment.visits : null,
                    CommentCount = type == 3 ? x.Comments.Count() : 0,
                    CoverFile = x.attachment.FileName, Protected = x.IsDefault || x.IsAbout || x.IsContact || x.IsRegister || x.IsSuperDeal
                }).ToList();
                var mediaIds = type == 5 || type == 7 ? pageRows.Take(size).Select(x => x.Id).ToArray() : new int[0];
                var productLinks = uow.context.ContentProducts.AsNoTracking().Where(x => mediaIds.Contains(x.ContentId))
                    .Select(x => new { x.ContentId, x.ProductId, x.Product.Title, x.Product.PageAddress }).ToList().ToLookup(x => x.ContentId);
                var items = pageRows.Take(size).Select(x => new {
                    x.Id, x.Title, x.IsActive, x.DisplaySort, x.PageAddress, x.Category, x.CoverFile, x.Protected, x.Visits, x.CommentCount, x.Duration, x.MediaPlays, x.BlogMain, x.ChiefEditor, x.LanguageId,
                    InsertTime = x.InsertDate.ToString("HH:mm", CultureInfo.InvariantCulture),
                    UpdateDay = x.UpdateDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Products = productLinks[x.Id].GroupBy(p => p.ProductId).Select(p => p.First()).Select(p => new {
                        Id = p.ProductId, p.Title, Path = "/tfp/" + p.ProductId + "/" + EditorialSlug(p.PageAddress)
                    }).ToList(),
                    InsertDay = x.InsertDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Scheduled = x.IsActive && x.StartDate > DateTime.Now,
                    PublicPath = (type == 3 || type == 5 || type == 7) && x.IsActive && !(x.StartDate > DateTime.Now)
                        ? "/tfmag/" + (type == 3 ? "blog" : type == 5 ? "video" : "podcast") + "/" + x.Id + "/" + EditorialSlug(x.PageAddress)
                        : null
                }).ToList();
                var languages = uow.SettingRepository.GetQueryList().AsNoTracking().Where(x => x.LanguageId.HasValue)
                    .OrderBy(x => x.LanguageId).Select(x => new { Id = x.LanguageId, Title = x.SettingName }).ToList();
                return Json(new { items, hasNext = pageRows.Count > size && page < 10000, categories, languages,
                    canCreate = ModulePermission.check(staff.Id, 4, 1), canEdit = ModulePermission.check(staff.Id, 4, 2),
                    canDelete = ModulePermission.check(staff.Id, 4, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        private static bool ParseEditorialDay(string input, out DateTime? date)
        {
            date = null;
            if (string.IsNullOrEmpty(input)) return true;
            DateTime parsed;
            if (!DateTime.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) ||
                parsed.Year < 1753 || parsed.Date == DateTime.MaxValue.Date) return false;
            date = parsed;
            return true;
        }

        private static string EditorialSlug(string value) =>
            Uri.EscapeDataString(CoreLib.Infrastructure.CommonFunctions.NormalizeAddress((value ?? "").ToLowerInvariant()) ?? "");

        public sealed class EditorialInput
        {
            public int Type { get; set; }
            public int Id { get; set; }
            public string Operation { get; set; }
            public string Title { get; set; }
            public string PageAddress { get; set; }
            public string Descr { get; set; }
            public string Summary { get; set; }
            [AllowHtml] public string Body { get; set; }
            public short? LanguageId { get; set; }
            public int? CatId { get; set; }
            public bool Active { get; set; }
            public int DisplaySort { get; set; }
            public int ReadMinuts { get; set; }
            public int Duration { get; set; }
            public string Start { get; set; }
            public Guid? Cover { get; set; }
            public Guid? BlogCover { get; set; }
            public Guid? Video { get; set; }
            public Guid? Audio { get; set; }
            public bool BlogMain { get; set; }
            public bool ChiefEditor { get; set; }
            public bool HasContact { get; set; }
            public string Icon { get; set; }
            public string Extras { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> SaveEditorialContent(EditorialInput input)
        {
            if (input == null || !ModelState.IsValid || !EditorialType(input.Type)) return Fail(400);
            short access;
            switch (input.Operation)
            {
                case "create": access = 1; break;
                case "edit": case "toggle": access = 2; break;
                case "delete": access = 3; break;
                default: return Fail(400);
            }
            var staff = await EditorialStaff(access);
            if (staff == null) return Fail(403);
            try
            {
                using (var uow = new UnitOfWorkClass())
                {
                    var row = access == 1 ? new Content { ContentTypeId = input.Type, UserId = staff.Id, InsertDate = DateTime.Now }
                        : uow.ContentRepository.GetByID(input.Id);
                    if (row == null || row.ContentTypeId != input.Type) return Fail(404);
                    if (access == 3)
                    {
                        if (SystemPage(row) || !uow.ContentRepository.Delete(row)) return Fail(409);
                    }
                    else if (input.Operation == "toggle")
                    {
                        if (!input.Active && SystemPage(row)) return Fail(409);
                        row.IsActive = input.Active;
                        row.UpdateDate = DateTime.Now;
                    }
                    else
                    {
                        var title = (input.Title ?? "").Trim();
                        var address = (input.PageAddress ?? "").Trim();
                        var summary = (input.Summary ?? "").Trim();
                        var descr = (input.Descr ?? "").Trim();
                        if (title.Length == 0 || title.Length > 100 || address.Length == 0 || address.Length > 80 ||
                            (row.PageAddress != address && !Regex.IsMatch(address, @"\A[\p{L}\p{M}\p{N}\p{Pd}_\x20\u200c]+\z")) ||
                            descr.Length == 0 || descr.Length > 150 || summary.Length == 0 || summary.Length > 10000 || input.Icon?.Length > 100 ||
                            input.DisplaySort < 0 || input.ReadMinuts < 0 || input.Duration < 0) return Fail(400);
                        if (!ValidPopup(input.Body, 150000) && !string.IsNullOrEmpty(input.Body) && input.Body != row.Data) return Fail(422);
                        if (SystemPage(row) && row.IsActive && !input.Active) return Fail(409);
                        if (input.CatId.HasValue && input.CatId != row.CatId &&
                            !uow.CategoryRepository.GetQueryList().Any(x => x.Id == input.CatId && x.ContentTypeId == input.Type)) return Fail(400);
                        if (input.LanguageId.HasValue && input.LanguageId != row.LanguageId &&
                            !uow.SettingRepository.GetQueryList().Any(x => x.LanguageId == input.LanguageId)) return Fail(400);
                        if (row.Cover != input.Cover) MediaName(uow, input.Cover, "image");
                        if (row.BlogCover != input.BlogCover) MediaName(uow, input.BlogCover, "image");
                        if (input.Type == 5 && row.Video != input.Video) MediaName(uow, input.Video, "video");
                        if (input.Type == 7 && row.Audio != input.Audio && input.Audio.HasValue &&
                            !Regex.IsMatch(MediaName(uow, input.Audio, null), @"\.(mp3|wav|ogg|oga|m4a|aac|flac|opus)$", RegexOptions.IgnoreCase)) return Fail(400);
                        var oldVideo = row.Video; var oldAudio = row.Audio; var oldCover = row.Cover;
                        row.Icon = input.Icon;
                        row.Title = title; row.PageAddress = address; row.Abstract = summary; row.Descr = descr;
                        row.Data = input.Body; row.LanguageId = input.LanguageId; row.CatId = input.CatId;
                        row.IsActive = input.Active; row.DisplaySort = input.DisplaySort; row.ReadMinuts = input.ReadMinuts;
                        row.StartDate = ToolDate(input.Start); row.Cover = input.Cover; row.BlogCover = input.BlogCover;
                        row.BlogMain = input.BlogMain; row.ChiefEditor = input.ChiefEditor; row.HasContact = input.HasContact;
                        if (input.Type == 5) { row.Video = input.Video; row.duration = input.Duration; }
                        if (input.Type == 7) { row.Audio = input.Audio; row.duration = input.Duration; }
                        if (access == 1) uow.ContentRepository.Insert(row); else row.UpdateDate = DateTime.Now;
                        if (!string.IsNullOrWhiteSpace(input.Extras))
                        {
                            if (input.Extras.Length > 100000) return Fail(400);
                            ApplyEditorialExtras(uow, row, Newtonsoft.Json.JsonConvert.DeserializeObject<EditorialExtras>(input.Extras), oldVideo, oldAudio, oldCover);
                        }
                    }
                    uow.Save();
                    return Json(new { ok = true, id = row.Id });
                }
            }
            catch (EditorialConflictException) { return Fail(409); }
            catch (Newtonsoft.Json.JsonException) { return Fail(400); }
            catch (FormatException) { return Fail(400); }
            catch (DbUpdateException) { return Fail(409); }
            catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
        }

        private sealed class EditorialConflictException : Exception { }
        private sealed class EditorialExtras
        {
            public int[] Tags { get; set; }
            public EditorialSource[] Sources { get; set; }
            public EditorialImage[] Images { get; set; }
            public EditorialProduct[] Products { get; set; }
        }
        private sealed class EditorialSource { public int Id { get; set; } public string Title { get; set; } public string Link { get; set; } }
        private sealed class EditorialImage { public int Id { get; set; } public Guid? Cover { get; set; } public string Title { get; set; } }
        private sealed class EditorialProduct { public int Id { get; set; } public int Kind { get; set; } }

        private static void ApplyEditorialExtras(UnitOfWorkClass uow, Content row, EditorialExtras extras, Guid? oldVideo, Guid? oldAudio, Guid? oldCover)
        {
            if (extras == null) throw new FormatException();
            var db = uow.context;
            if (extras.Tags != null)
            {
                if (extras.Tags.Length > 200) throw new FormatException();
                var ids = extras.Tags.Distinct().ToArray();
                var tags = db.Tags.Where(x => ids.Contains(x.Id)).ToList();
                if (tags.Count != ids.Length) throw new FormatException();
                if (row.Id > 0) db.Entry(row).Collection(x => x.Tags).Load();
                if (row.Tags == null) row.Tags = new System.Collections.Generic.List<Tag>();
                foreach (var tag in row.Tags.Where(x => !ids.Contains(x.Id)).ToList()) row.Tags.Remove(tag);
                foreach (var tag in tags.Where(x => !row.Tags.Any(old => old.Id == x.Id))) row.Tags.Add(tag);
            }
            if (extras.Sources != null)
            {
                if (extras.Sources.Length > 100 || extras.Sources.Any(x => x == null || string.IsNullOrWhiteSpace(x.Title) ||
                    x.Title.Length > 100 || x.Link?.Length > 2000)) throw new FormatException();
                var existing = db.Sources.Where(x => x.ContentId == row.Id).ToDictionary(x => x.Id);
                var used = new System.Collections.Generic.HashSet<int>();
                foreach (var draft in extras.Sources)
                {
                    Source source;
                    if (draft.Id == 0) source = db.Sources.Add(new Source { Content = row });
                    else if (!existing.TryGetValue(draft.Id, out source) || !used.Add(draft.Id)) throw new FormatException();
                    if (source.Link != draft.Link && !SafeToolLink(draft.Link)) throw new FormatException();
                    source.Title = draft.Title.Trim(); source.Link = draft.Link?.Trim() ?? "";
                }
                db.Sources.RemoveRange(existing.Values.Where(x => !used.Contains(x.Id)));
            }
            if (extras.Images != null)
            {
                if (extras.Images.Length > 100 || extras.Images.Any(x => x == null || string.IsNullOrWhiteSpace(x.Title) || x.Title.Length > 100)) throw new FormatException();
                var existing = db.OtherImages.Where(x => x.ContentId == row.Id).ToDictionary(x => x.Id);
                var used = new System.Collections.Generic.HashSet<int>();
                for (var index = 0; index < extras.Images.Length; index++)
                {
                    var draft = extras.Images[index];
                    OtherImage image;
                    if (draft.Id == 0 && draft.Cover.HasValue) image = db.OtherImages.Add(new OtherImage { Content = row });
                    else if (!existing.TryGetValue(draft.Id, out image) || !used.Add(draft.Id)) throw new FormatException();
                    if (image.Cover != draft.Cover) MediaName(uow, draft.Cover, "image");
                    image.Cover = draft.Cover; image.Title = draft.Title ?? ""; image.DisplaySort = index;
                }
                db.OtherImages.RemoveRange(existing.Values.Where(x => !used.Contains(x.Id)));
            }
            if (extras.Products == null) return;
            if (extras.Products.Length > 200 || extras.Products.Any(x => x == null || x.Id < 1 || x.Kind < 0 || x.Kind > 3)) throw new FormatException();
            var oldLinks = db.ContentProducts.Include(x => x.Product).Where(x => x.ContentId == row.Id).ToList();
            var wanted = extras.Products.Select(x => Tuple.Create(x.Id, x.Kind)).ToList();
            if (wanted.Distinct().Count() != wanted.Count) throw new FormatException();
            var allowed = row.ContentTypeId == 5 ? new[] { 0, 1, 3 } : row.ContentTypeId == 7 ? new[] { 2 } : new int[0];
            foreach (var link in oldLinks.Where(x => allowed.Contains((int)x.contentProductType) &&
                !wanted.Contains(Tuple.Create(x.ProductId, (int)x.contentProductType))))
            {
                var kind = (int)link.contentProductType;
                if (!db.ContentProducts.Any(x => x.ContentId != row.Id && x.ProductId == link.ProductId && (int)x.contentProductType == kind))
                    SetEditorialProduct(link.Product, kind, null, null, oldVideo, oldAudio, oldCover, true);
                db.ContentProducts.Remove(link);
            }
            foreach (var pair in wanted)
            {
                var old = oldLinks.FirstOrDefault(x => x.ProductId == pair.Item1 && (int)x.contentProductType == pair.Item2);
                if (!allowed.Contains(pair.Item2))
                {
                    if (old == null) throw new FormatException();
                    continue;
                }
                if (old != null && oldCover == row.Cover && oldVideo == row.Video && oldAudio == row.Audio) continue;
                if (db.ContentProducts.Any(x => x.ContentId != row.Id && x.ProductId == pair.Item1 && (int)x.contentProductType == pair.Item2))
                    throw new EditorialConflictException();
                var product = old?.Product ?? db.Products.Find(pair.Item1);
                var media = pair.Item2 == 2 ? row.Audio ?? row.Video : row.Video;
                if (product == null || !media.HasValue) throw new FormatException();
                if (old == null) db.ContentProducts.Add(new contentProduct { Content = row, Product = product, contentProductType = (contentProductType)pair.Item2 });
                SetEditorialProduct(product, pair.Item2, media, row.Cover, oldVideo, oldAudio, oldCover, false);
            }
        }

        private static void SetEditorialProduct(Product product, int kind, Guid? media, Guid? cover, Guid? oldVideo, Guid? oldAudio, Guid? oldCover, bool onlyIfOwned)
        {
            switch (kind)
            {
                case 0:
                    if (!onlyIfOwned || product.Video == oldVideo && product.VideoCover == oldCover) { product.Video = media; product.VideoCover = cover; }
                    break;
                case 1:
                    if (!onlyIfOwned || product.VideoOnbox == oldVideo && product.VideoOnboxCover == oldCover) { product.VideoOnbox = media; product.VideoOnboxCover = cover; }
                    break;
                case 2:
                    if (!onlyIfOwned || product.Audio == (oldAudio ?? oldVideo) && product.AudioCover == oldCover) { product.Audio = media; product.AudioCover = cover; }
                    break;
                case 3:
                    if (!onlyIfOwned || product.VideoInstallationGuide == oldVideo && product.VideoInstallationGuideCover == oldCover)
                    { product.VideoInstallationGuide = media; product.VideoInstallationGuideCover = cover; }
                    break;
            }
        }

        [HttpGet]
        public async Task<ActionResult> EditorialLookup(string kind, string q = null)
        {
            Response.Cache.SetNoStore();
            var staff = await EditorialStaff();
            if (staff == null) return Fail(403);
            if (q?.Length > 120 || (kind != "tags" && kind != "products")) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                q = (q ?? "").Trim();
                if (kind == "products")
                {
                    int id;
                    int.TryParse(q, out id);
                    var items = uow.context.Products.AsNoTracking().Where(x => x.Id == id || x.Title.Contains(q))
                        .OrderByDescending(x => x.Id == id).ThenByDescending(x => x.Id).Take(25).Select(x => new { x.Id, x.Title }).ToList();
                    return Json(new { items }, JsonRequestBehavior.AllowGet);
                }
                var tags = uow.context.Tags.AsNoTracking().Where(x => x.TagName.Contains(q)).OrderByDescending(x => x.Id)
                    .Take(40).Select(x => new { x.Id, Title = x.TagName }).ToList();
                return Json(new { items = tags, canCreate = ModulePermission.check(staff.Id, 4, 1),
                    canEdit = ModulePermission.check(staff.Id, 4, 2), canDelete = ModulePermission.check(staff.Id, 4, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveEditorialTag(string operation, int id = 0, string title = null, short? languageId = null)
        {
            Response.Cache.SetNoStore();
            short permission;
            switch (operation)
            {
                case "create": permission = 1; break;
                case "edit": permission = 2; break;
                case "delete": permission = 3; break;
                default: return Fail(400);
            }
            if (!ModelState.IsValid || (permission != 1 && id < 1)) return Fail(400);
            if (await EditorialStaff(permission) == null) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var tag = permission == 1 ? new Tag() : db.Tags.Find(id);
                if (tag == null) return Fail(404);
                if (permission == 3)
                {
                    if (db.Tags.Any(x => x.Id == id && (x.Content.Any() || x.Product.Any() || x.TagFAQs.Any() || x.MetaSeos.Any())))
                        return Fail(409);
                    db.Tags.Remove(tag);
                }
                else
                {
                    title = (title ?? "").Trim();
                    if (title.Length == 0 || title.Length > 100) return Fail(400);
                    if (db.Tags.Any(x => x.TagName == title && x.Id != id)) return Fail(409);
                    if (permission == 1)
                    {
                        if (languageId.HasValue && !db.Settings.Any(x => x.LanguageId == languageId)) return Fail(400);
                        tag.Title = title; tag.MetaDescription = title; tag.LanguageId = languageId; db.Tags.Add(tag);
                    }
                    tag.TagName = title;
                }
                try { uow.Save(); }
                catch (DbUpdateException) { return Fail(409); }
                catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
                return Json(new { item = new { tag.Id, Title = tag.TagName } });
            }
        }
    }
}
