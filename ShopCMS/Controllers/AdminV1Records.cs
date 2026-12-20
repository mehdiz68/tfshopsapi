using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;
using System.Web.Mvc;
using Domain;
using Microsoft.AspNet.Identity;
using TfShop.Infrastructure.Security;
using UnitOfWork;

namespace TfShop.Controllers
{
    public sealed partial class AdminV1Controller
    {
        private async Task<ApplicationUser> TagStaff(short? access = null)
        {
            var staff = await Staff();
            return staff != null && (await Users.GetRolesAsync(staff.Id)).Any(CommentRoles.Contains)
                && ModulePermission.check(staff.Id, 2, access) ? staff : null;
        }

        [HttpGet]
        public async Task<ActionResult> AdminTags(int? id = null, int page = 1, string q = null, short? language = null, bool? today = null, string sort = null)
        {
            Response.Cache.SetNoStore();
            var staff = await TagStaff();
            if (staff == null) return Fail(403);
            if (!ModelState.IsValid || id < 1 || page < 1 || page > 10000 || q?.Length > 120 ||
                !new[] { null, "", "name", "nameDesc", "today", "todayDesc", "language", "languageDesc" }.Contains(sort)) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var tags = db.Tags.AsNoTracking().AsQueryable();
                const int size = 25;
                if (id.HasValue)
                {
                    var item = tags.Where(x => x.Id == id).Select(x => new { x.Id, x.TagName, x.Title, x.MetaDescription, x.Data, x.LanguageId, x.Today }).SingleOrDefault();
                    if (item == null) return Fail(404);
                    var products = tags.Where(x => x.Id == id).SelectMany(x => x.Product)
                        .OrderBy(x => x.Id).Skip((page - 1) * size).Take(size + 1).Select(x => new {x.Id, x.Title }).ToList();
                    return Json(new { item, products = products.Take(size), hasNext = products.Count > size && page < 10000 }, JsonRequestBehavior.AllowGet);
                }
                if (!string.IsNullOrWhiteSpace(q)) { q = q.Trim(); tags = tags.Where(x => x.TagName.Contains(q) || x.Title.Contains(q)); }
                if (today.HasValue) tags = tags.Where(x => x.Today == today);
                if (language.HasValue) tags = tags.Where(x => x.LanguageId == language);
                var ordered = sort == "name" ? tags.OrderBy(x => x.TagName) : sort == "nameDesc" ? tags.OrderByDescending(x => x.TagName)
                    : sort == "today" ? tags.OrderBy(x => x.Today) : sort == "todayDesc" ? tags.OrderByDescending(x => x.Today)
                    : sort == "language" ? tags.OrderBy(x => x.LanguageId) : sort == "languageDesc" ? tags.OrderByDescending(x => x.LanguageId)
                    : tags.OrderByDescending(x => x.Id);
                var items = ordered.ThenByDescending(x => x.Id).Skip((page - 1) * size).Take(size + 1)
                    .Select(x => new { x.Id, x.TagName, x.Title, x.LanguageId, x.Today, Products = x.Product.Count(), Contents = x.Content.Count() }).ToList();
                var languages = db.Settings.AsNoTracking().Where(x => x.LanguageId.HasValue)
                    .Select(x => new { Id = x.LanguageId, Title = x.SettingName }).OrderBy(x => x.Id).ToList();
                return Json(new { items = items.Take(size).Select(x => new { x.Id, x.TagName, x.Title, x.LanguageId, x.Today, x.Products, x.Contents,
                    Path = "/ptag/" + x.Id + "/" + EditorialSlug(x.TagName) }),
                    languages, hasNext = items.Count > size && page < 10000,
                    canCreate = ModulePermission.check(staff.Id, 2, 1), canEdit = ModulePermission.check(staff.Id, 2, 2),
                    canDelete = ModulePermission.check(staff.Id, 2, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        private sealed class RecordChoice { public int Id { get; set; } public string Title { get; set; } }

        private static IQueryable<RecordChoice> TagDestinations(UnitOfWorkClass uow, int type)
        {
            var db = uow.context;
            switch (type)
            {
                case 1: return db.Contents.Where(x => x.IsActive && (x.ContentTypeId == 3 || x.ContentTypeId == 5 || x.ContentTypeId == 7))
                    .Select(x => new RecordChoice { Id = x.Id, Title = x.Title });
                case 2: return db.Categories.Where(x => x.IsActive).Select(x => new RecordChoice { Id = x.Id, Title = x.Title });
                case 3: return db.Tags.Select(x => new RecordChoice { Id = x.Id, Title = x.TagName });
                case 4: case 5: return db.ProductCategories.Where(x => x.IsActive).Select(x => new RecordChoice { Id = x.Id, Title = x.Title ?? x.Name });
                case 6: return db.Brands.Select(x => new RecordChoice { Id = x.Id, Title = x.PersianName ?? x.Name });
                case 7: return db.Products.Select(x => new RecordChoice { Id = x.Id, Title = x.Title });
                default: return null;
            }
        }

        [HttpGet]
        public async Task<ActionResult> AdminTagTargets(int type, string q = null, int? exclude = null)
        {
            Response.Cache.SetNoStore();
            if (await TagStaff() == null) return Fail(403);
            if (!ModelState.IsValid || type < 1 || type > 7 || q?.Length > 120) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                q = (q ?? "").Trim();
                int numeric;
                int.TryParse(q, out numeric);
                var query = TagDestinations(uow, type);
                if (type == 3 && exclude.HasValue) query = query.Where(x => x.Id != exclude);
                var items = query.Where(x => x.Id == numeric || x.Title.Contains(q)).OrderByDescending(x => x.Id == numeric)
                    .ThenByDescending(x => x.Id).Take(30).ToList();
                return Json(new { items }, JsonRequestBehavior.AllowGet);
            }
        }

        private static string TagDestinationUrl(UnitOfWorkClass uow, int type, int id)
        {
            var db = uow.context;
            switch (type)
            {
                case 1:
                    var content = db.Contents.Find(id);
                    return "/tfmag/" + (content.ContentTypeId == 5 ? "video" : content.ContentTypeId == 7 ? "podcast" : "blog") + "/" + id + "/" + EditorialSlug(content.PageAddress);
                case 2:
                    var category = db.Categories.Find(id);
                    return "/tfmag/" + (category.ContentTypeId == 5 ? "videoCategory" : category.ContentTypeId == 7 ? "podcastCategory" : "category") + "/" + id + "/" + EditorialSlug(category.PageAddress);
                case 3: return "/ptag/" + id + "/" + EditorialSlug(db.Tags.Find(id).TagName);
                case 4: case 5:
                    var group = db.ProductCategories.Find(id);
                    return (type == 4 ? "/tfc/" : "/tfs/") + id + "/" + EditorialSlug(type == 4 ? group.PageAddress : group.PageAddress2 ?? group.PageAddress);
                case 6: return "/tfb/" + id + "/" + EditorialSlug(db.Brands.Find(id).Title);
                case 7: return "/tfp/" + id + "/" + EditorialSlug(db.Products.Find(id).PageAddress);
                default: throw new FormatException();
            }
        }

        public sealed class AdminTagInput
        {
            public string Operation { get; set; }
            public int Id { get; set; }
            public string TagName { get; set; }
            public string Title { get; set; }
            public string MetaDescription { get; set; }
            [AllowHtml] public string Body { get; set; }
            public short? LanguageId { get; set; }
            public bool Today { get; set; }
            public int ProductId { get; set; }
            public int DestinationType { get; set; }
            public int DestinationId { get; set; }
            public string DestinationUrl { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> SaveAdminTag(AdminTagInput input)
        {
            Response.Cache.SetNoStore();
            if (input == null || !ModelState.IsValid) return Fail(400);
            short access;
            switch (input.Operation)
            {
                case "create": access = 1; break;
                case "edit": case "addProduct": case "removeProduct": access = 2; break;
                case "delete": access = 3; break;
                default: return Fail(400);
            }
            if (access != 1 && input.Id < 1) return Fail(400);
            if (await TagStaff(access) == null) return Fail(403);
            try
            {
                using (var uow = new UnitOfWorkClass())
                using (var transaction = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var db = uow.context;
                    var row = access == 1 ? new Tag() : db.Tags.Find(input.Id);
                    if (row == null) return Fail(404);
                    if (access == 3)
                    {
                        if (input.DestinationType < 0 || input.DestinationType > 7) return Fail(400);
                        string destination;
                        if (input.DestinationType == 0)
                        {
                            destination = (input.DestinationUrl ?? "").Trim();
                            if (destination.Length == 0 || destination.Length > 2000 || destination.StartsWith("#") || !SafeToolLink(destination)) return Fail(400);
                            var path = Uri.TryCreate(destination, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https") ? uri.AbsolutePath : destination;
                            if (Regex.IsMatch(Uri.UnescapeDataString(path), @"\A/ptag/0*" + row.Id + @"(?:[/#?]|\z)", RegexOptions.IgnoreCase)) return Fail(400);
                        }
                        else
                        {
                            if (input.DestinationId < 1 || input.DestinationType == 3 && input.DestinationId == row.Id ||
                                !TagDestinations(uow, input.DestinationType).Any(x => x.Id == input.DestinationId)) return Fail(400);
                            destination = TagDestinationUrl(uow, input.DestinationType, input.DestinationId);
                        }
                        if (db.RedirectUrls.Any(x => x.SourceTypeId == 3 && x.SourceLinkId == row.Id)) return Fail(409);
                        db.RedirectUrls.Add(new RedirectUrl { SourceTypeId = 3, SourceLinkId = row.Id, DestinationTypeId = input.DestinationType,
                            DestinationLinkId = input.DestinationType == 0 ? 0 : input.DestinationId, SourceUrl = "/PTag/" + row.Id + "/" + EditorialSlug(row.TagName),
                            DestinationUrl = destination, Title = "Tag: " + row.TagName, IsActive = true });
                        db.Entry(row).Collection(x => x.Content).Load();
                        db.Entry(row).Collection(x => x.Product).Load();
                        db.Entry(row).Collection(x => x.MetaSeos).Load();
                        row.Content.Clear(); row.Product.Clear(); row.MetaSeos.Clear();
                        db.Tags.Remove(row);
                    }
                    else if (input.Operation == "addProduct" || input.Operation == "removeProduct")
                    {
                        if (input.ProductId < 1) return Fail(400);
                        var product = db.Products.Find(input.ProductId);
                        if (product == null) return Fail(404);
                        var linked = db.Entry(row).Collection(x => x.Product).Query().Any(x => x.Id == input.ProductId);
                        if (input.Operation == "addProduct" && !linked || input.Operation == "removeProduct" && linked)
                        {
                            db.Entry(row).Collection(x => x.Product).Query().Where(x => x.Id == input.ProductId).Load();
                            if (row.Product == null) row.Product = new List<Product>();
                            if (input.Operation == "addProduct") row.Product.Add(product); else row.Product.Remove(product);
                        }
                    }
                    else
                    {
                        var name = (input.TagName ?? "").Trim(); var title = (input.Title ?? "").Trim(); var meta = (input.MetaDescription ?? "").Trim();
                        if (name.Length == 0 || name.Length > 100 || title.Length == 0 || title.Length > 100 || meta.Length == 0 || meta.Length > 160 ||
                            input.LanguageId.HasValue && input.LanguageId != row.LanguageId && !db.Settings.Any(x => x.LanguageId == input.LanguageId)) return Fail(400);
                        if (!string.IsNullOrEmpty(input.Body) && input.Body != row.Data && !ValidPopup(input.Body, 150000)) return Fail(422);
                        if (db.Tags.Any(x => x.TagName == name && x.Id != row.Id)) return Fail(409);
                        row.TagName = name; row.Title = title; row.MetaDescription = meta; row.Data = input.Body; row.LanguageId = input.LanguageId; row.Today = input.Today;
                        if (access == 1) db.Tags.Add(row);
                    }
                    uow.Save(); transaction.Commit();
                    return Json(new { ok = true, id = row.Id });
                }
            }
            catch (FormatException) { return Fail(400); }
            catch (DbUpdateException) { return Fail(409); }
            catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
        }

        private sealed class ContactRecord
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Email { get; set; }
            public string Phone { get; set; }
            public string Message { get; set; }
            public int ContentId { get; set; }
            public string Title { get; set; }
            public bool Seen { get; set; }
            public DateTime InsertDate { get; set; }
            public string Stamp => InsertDate.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        }

        private static IQueryable<ContactRecord> ContactRows(IQueryable<ContactUs> rows) => rows.Select(x => new ContactRecord {
            Id = x.Id, Name = x.FullName, Email = x.Email, Phone = x.Tele, Message = x.Message, ContentId = x.ContentId,
            Title = x.Content.Title, Seen = x.IsVisit, InsertDate = x.InsertDate
        });

        private static bool ContactReplies => string.Equals(ConfigurationManager.AppSettings["AdminContactRepliesEnabled"], "true", StringComparison.OrdinalIgnoreCase);
        private static bool ContactSms => ContactReplies && new[] { "1", "2" }.Contains(ConfigurationManager.AppSettings["SMSCompany"]);
        private static bool ContactEmail => ContactReplies && !string.IsNullOrWhiteSpace(ConfigurationManager.AppSettings["smtp"]);

        [HttpGet]
        public async Task<ActionResult> ContactReports(int? id = null, int page = 1, string q = null, short? language = null,
            bool? seen = null, string fromDay = null, string toDay = null, string sort = null)
        {
            Response.Cache.SetNoStore();
            var staff = await InteractionStaff(false);
            if (staff == null) return Fail(403);
            DateTime? from, to;
            if (!ModelState.IsValid || id < 1 || page < 1 || page > 10000 || q?.Length > 120 ||
                !new[] { null, "", "oldest", "name", "nameDesc", "seen", "unseen" }.Contains(sort) ||
                !ParseEditorialDay(fromDay, out from) || !ParseEditorialDay(toDay, out to) || from > to) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var scope = db.ContactUs.AsNoTracking().AsQueryable();
                if (id.HasValue)
                {
                    var item = ContactRows(scope.Where(x => x.Id == id)).SingleOrDefault();
                    if (item == null) return Fail(404);
                    return Json(new { item }, JsonRequestBehavior.AllowGet);
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    q = q.Trim();
                    scope = scope.Where(x => x.FullName.Contains(q) || x.Email.Contains(q) || x.Tele.Contains(q) || x.Content.Title.Contains(q));
                }
                if (language.HasValue) scope = scope.Where(x => x.Content.LanguageId == language);
                if (seen.HasValue) scope = scope.Where(x => x.IsVisit == seen);
                if (from.HasValue) scope = scope.Where(x => x.InsertDate >= from);
                if (to.HasValue) { var end = to.Value.AddDays(1); scope = scope.Where(x => x.InsertDate < end); }
                var ordered = sort == "oldest" ? scope.OrderBy(x => x.InsertDate) : sort == "name" ? scope.OrderBy(x => x.FullName)
                    : sort == "nameDesc" ? scope.OrderByDescending(x => x.FullName) : sort == "seen" ? scope.OrderByDescending(x => x.IsVisit)
                    : sort == "unseen" ? scope.OrderBy(x => x.IsVisit) : scope.OrderByDescending(x => x.InsertDate);
                const int size = 25;
                var rows = ContactRows(ordered.ThenByDescending(x => x.Id).Skip((page - 1) * size).Take(size + 1)).ToList();
                foreach (var row in rows) if (row.Message?.Length > 250) row.Message = row.Message.Substring(0, 250) + "…";
                var languages = db.Settings.AsNoTracking().Where(x => x.LanguageId.HasValue)
                    .Select(x => new { Id = x.LanguageId, Title = x.SettingName }).OrderBy(x => x.Id).ToList();
                var edit = ModulePermission.check(staff.Id, 17, 2);
                return Json(new { items = rows.Take(size), languages, hasNext = rows.Count > size && page < 10000, canEdit = edit,
                    canDelete = ModulePermission.check(staff.Id, 17, 3), canSms = edit && ContactSms, canEmail = edit && ContactEmail }, JsonRequestBehavior.AllowGet);
            }
        }

        public sealed class ContactInput
        {
            public int Id { get; set; }
            public string Operation { get; set; }
            public string Name { get; set; }
            public string Email { get; set; }
            public string Phone { get; set; }
            public string Message { get; set; }
            public bool Seen { get; set; }
            public string Stamp { get; set; }
            public string Subject { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> SaveContactReport(ContactInput input)
        {
            Response.Cache.SetNoStore();
            if (input == null || input.Id < 1 || !ModelState.IsValid) return Fail(400);
            short? access;
            switch (input.Operation)
            {
                case "seen": access = null; break;
                case "edit": case "unseen": case "sms": case "email": access = 2; break;
                case "delete": access = 3; break;
                default: return Fail(400);
            }
            var staff = await InteractionStaff(false, access);
            if (staff == null) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var row = uow.context.ContactUs.Find(input.Id);
                if (row == null) return Fail(404);
                try
                {
                    if (input.Operation == "sms" || input.Operation == "email")
                    {
                        var isSms = input.Operation == "sms";
                        if (isSms ? !ContactSms : !ContactEmail) return Fail(403);
                        var message = (input.Message ?? "").Trim();
                        if (message.Length == 0 || message.Length > (isSms ? 500 : 12000)) return Fail(400);
                        if (isSms)
                        {
                            var phone = Regex.Replace((row.Tele ?? "").Trim(), @"[\s\-()]", "");
                            if (phone.StartsWith("+98")) phone = "0" + phone.Substring(3);
                            if (!Regex.IsMatch(phone, @"\A09[0-9]{9}\z")) return Fail(400);
                            await new SmsService().SendMultiDestinationAsync(message, new List<string> { phone });
                        }
                        else
                        {
                            var subject = (input.Subject ?? "").Trim();
                            if (!ValidCommentEmail(row.Email) || subject.Length == 0 || subject.Length > 160 || subject.Any(char.IsControl)) return Fail(400);
                            await new EmailService().SendAsync(new IdentityMessage { Destination = row.Email, Subject = subject,
                                Body = HttpUtility.HtmlEncode(message).Replace("\n", "<br />") });
                        }
                        try { TfShop.Infrastructure.EventLog.Logger.Add(3, "AdminContactReports", input.Operation, true, 200, "id=" + row.Id, DateTime.Now, staff.Id); }
                        catch (Exception) { }
                        return Json(new { ok = true, id = row.Id });
                    }
                    if (access == 3) uow.context.ContactUs.Remove(row);
                    else if (input.Operation == "edit")
                    {
                        var name = (input.Name ?? "").Trim(); var email = (input.Email ?? "").Trim(); var phone = (input.Phone ?? "").Trim();
                        var message = (input.Message ?? "").Trim();
                        if (name.Length == 0 || name.Length > 100 || email.Length > 255 || !ValidCommentEmail(email) ||
                            phone.Length > 15 || message.Length == 0 || message.Length > 12000) return Fail(400);
                        if (!string.IsNullOrWhiteSpace(input.Stamp))
                        {
                            var date = ToolDate(input.Stamp).Value;
                            if (date.Year < 1753) return Fail(400);
                            if (row.InsertDate.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) != input.Stamp) row.InsertDate = date;
                        }
                        row.FullName = name; row.Email = email; row.Tele = phone; row.Message = message; row.IsVisit = input.Seen;
                    }
                    else row.IsVisit = input.Operation == "seen";
                    uow.Save();
                    return Json(new { ok = true, id = row.Id });
                }
                catch (FormatException) { return Fail(400); }
                catch (DbUpdateException) { return Fail(409); }
                catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
                catch (Exception) when (input.Operation == "sms" || input.Operation == "email") { return Fail(502); }
            }
        }
    }
}
