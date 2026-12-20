using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.Entity;
using System.Data.Entity.Infrastructure;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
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
        private static readonly string[] CommentRoles = { "Admin", "Support", "SuperUser" };
        private static readonly string[] FaqRoles = { "Admin", "Security", "SuperUser" };

        private async Task<ApplicationUser> InteractionStaff(bool faq, short? access = null)
        {
            var staff = await Staff();
            if (staff == null || !(await Users.GetRolesAsync(staff.Id)).Any((faq ? FaqRoles : CommentRoles).Contains) ||
                !ModulePermission.check(staff.Id, faq ? 1 : 17, access)) return null;
            return staff;
        }

        private sealed class CommentRow
        {
            public int Id { get; set; }
            public int ContentId { get; set; }
            public int? Parent { get; set; }
            public string Title { get; set; }
            public string FullName { get; set; }
            public string Email { get; set; }
            public string Message { get; set; }
            public bool Active { get; set; }
            public bool Visited { get; set; }
            public bool AuthorSeen { get; set; }
            public int Positive { get; set; }
            public int Negative { get; set; }
            public int ReplyCount { get; set; }
            public DateTime InsertDate { get; set; }
            public string Stamp => InsertDate.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        }

        private static IQueryable<CommentRow> ProjectComments(IQueryable<Comment> rows) => rows.Select(x => new CommentRow {
            Id = x.Id, ContentId = x.ContentId, Title = x.Content.Title, Parent = x.ParrentId, Email = x.Email, FullName = x.FullName,
            Message = x.Message, Active = x.IsActive, Visited = x.Visited, AuthorSeen = x.IsAuthorSeen, InsertDate = x.InsertDate,
            Positive = x.PositiveRating, Negative = x.NegativeRating, ReplyCount = x.ChildComment.Count()
        });

        [HttpGet]
        public async Task<ActionResult> ContentComments(int? contentId = null, int? id = null, int page = 1, string q = null,
            bool? active = null, bool? visited = null, short? language = null, string fromDay = null, string toDay = null, string sort = null)
        {
            Response.Cache.SetNoStore();
            var staff = await InteractionStaff(false);
            if (staff == null) return Fail(403);
            DateTime? from, to;
            if (!ModelState.IsValid || contentId < 1 || id < 1 || page < 1 || page > 10000 || q?.Length > 120 ||
                !new[] { null, "", "oldest", "name", "nameDesc", "seen", "unseen", "active", "inactive" }.Contains(sort) ||
                !ParseEditorialDay(fromDay, out from) || !ParseEditorialDay(toDay, out to) || from > to) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                var heading = contentId.HasValue ? db.Contents.Where(x => x.Id == contentId).Select(x => x.Title).FirstOrDefault() : null;
                if (contentId.HasValue && heading == null) return Fail(404);
                var scope = db.Comments.AsNoTracking().AsQueryable();
                if (contentId.HasValue) scope = scope.Where(x => x.ContentId == contentId);
                if (id.HasValue)
                {
                    var item = ProjectComments(scope.Where(x => x.Id == id)).SingleOrDefault();
                    if (item == null) return Fail(404);
                    const int replyLimit = 25;
                    var replies = ProjectComments(scope.Where(x => x.ParrentId == item.Id && x.ContentId == item.ContentId)
                        .OrderBy(x => x.InsertDate).ThenBy(x => x.Id).Skip((page - 1) * replyLimit).Take(replyLimit + 1)).ToList();
                    return Json(new { item, replies = replies.Take(replyLimit), hasNext = replies.Count > replyLimit && page < 10000 }, JsonRequestBehavior.AllowGet);
                }
                if (!string.IsNullOrWhiteSpace(q))
                {
                    q = q.Trim();
                    scope = scope.Where(x => x.FullName.Contains(q) || x.Email.Contains(q) || x.Content.Title.Contains(q) || x.Message.Contains(q));
                }
                if (active.HasValue) scope = scope.Where(x => x.IsActive == active.Value);
                if (visited.HasValue) scope = scope.Where(x => x.Visited == visited.Value);
                if (language.HasValue) scope = scope.Where(x => x.Content.LanguageId == language);
                if (from.HasValue) scope = scope.Where(x => x.InsertDate >= from);
                if (to.HasValue) { var end = to.Value.AddDays(1); scope = scope.Where(x => x.InsertDate < end); }
                var ordered = sort == "oldest" ? scope.OrderBy(x => x.InsertDate) : sort == "name" ? scope.OrderBy(x => x.FullName)
                    : sort == "nameDesc" ? scope.OrderByDescending(x => x.FullName) : sort == "seen" ? scope.OrderByDescending(x => x.Visited)
                    : sort == "unseen" ? scope.OrderBy(x => x.Visited) : sort == "active" ? scope.OrderByDescending(x => x.IsActive)
                    : sort == "inactive" ? scope.OrderBy(x => x.IsActive) : scope.OrderByDescending(x => x.InsertDate);
                const int size = 25;
                var pageRows = ProjectComments(ordered.ThenByDescending(x => x.Id).Skip((page - 1) * size).Take(size + 1)).ToList();
                foreach (var row in pageRows)
                    if (row.Message?.Length > 300) row.Message = row.Message.Substring(0, 300) + "…";
                var languages = db.Settings.AsNoTracking().Where(x => x.LanguageId.HasValue).OrderBy(x => x.LanguageId)
                    .Select(x => new { Id = x.LanguageId, Title = x.SettingName }).ToList();
                return Json(new { heading, languages, items = pageRows.Take(size), hasNext = pageRows.Count > size && page < 10000,
                    canCreate = ModulePermission.check(staff.Id, 17, 1), canEdit = ModulePermission.check(staff.Id, 17, 2),
                    canDelete = ModulePermission.check(staff.Id, 17, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        public sealed class CommentInput
        {
            public string Operation { get; set; }
            public int Id { get; set; }
            public int? ContentId { get; set; }
            public string FullName { get; set; }
            public string Email { get; set; }
            public string Message { get; set; }
            public bool Active { get; set; }
            public bool Visited { get; set; }
            public string Stamp { get; set; }
        }

        [HttpPost]
        public async Task<ActionResult> SaveContentComment(CommentInput input)
        {
            Response.Cache.SetNoStore();
            if (input == null || !ModelState.IsValid || input.ContentId < 1) return Fail(400);
            short? access;
            switch (input.Operation)
            {
                case "create": access = 1; break;
                case "edit": case "toggle": case "reply": case "unseen": access = 2; break;
                case "delete": access = 3; break;
                case "seen": access = null; break;
                default: return Fail(400);
            }
            if (input.Operation != "create" && input.Id < 1 || input.Operation == "create" && !input.ContentId.HasValue) return Fail(400);
            var staff = await InteractionStaff(false, access);
            if (staff == null) return Fail(403);
            IdentityMessage emailNotice = null;
            int id;
            try
            {
                using (var uow = new UnitOfWorkClass())
                using (var transaction = uow.context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var db = uow.context;
                    var row = input.Operation == "create" ? new Comment(input.ContentId.Value) { InsertDate = DateTime.Now }
                        : db.Comments.Include(x => x.Content).SingleOrDefault(x => x.Id == input.Id);
                    if (row == null || input.ContentId.HasValue && row.ContentId != input.ContentId) return Fail(404);
                    if (input.Operation == "create" && !db.Contents.Any(x => x.Id == row.ContentId)) return Fail(404);
                    var wasActive = row.IsActive;
                    var notify = false;
                    switch (input.Operation)
                    {
                        case "create":
                        case "edit":
                            var name = (input.FullName ?? "").Trim();
                            var mail = (input.Email ?? "").Trim();
                            if (name.Length == 0 || name.Length > 100 || mail.Length > 255 || !ValidCommentEmail(mail) ||
                                string.IsNullOrWhiteSpace(input.Message) || input.Message.Length > 12000) return Fail(400);
                            if (!string.IsNullOrEmpty(input.Stamp))
                            {
                                var date = ToolDate(input.Stamp).Value;
                                if (date.Year < 1753) return Fail(400);
                                if (row.InsertDate.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) != input.Stamp) row.InsertDate = date;
                            }
                            row.FullName = name; row.Email = mail; row.Message = input.Message.Trim();
                            row.IsActive = input.Active; row.Visited = input.Visited;
                            if (input.Operation == "create") db.Comments.Add(row); else notify = !wasActive && row.IsActive;
                            break;
                        case "toggle": row.IsActive = input.Active; notify = !wasActive && row.IsActive; break;
                        case "seen":
                            row.Visited = true;
                            if (row.Content.UserId == staff.Id) row.IsAuthorSeen = true;
                            break;
                        case "unseen": row.Visited = false; break;
                        case "reply":
                            if (string.IsNullOrWhiteSpace(input.Message) || input.Message.Length > 12000) return Fail(400);
                            db.Comments.Add(new Comment(row.ContentId) { ParentComment = row, InsertDate = DateTime.Now,
                                Email = "info@tfshops.com", FullName = "کارشناس سایت", Message = input.Message.Trim(),
                                IsActive = true, Visited = true, IsAuthorSeen = true });
                            row.IsActive = true; row.Visited = true; notify = !wasActive;
                            break;
                        case "delete":
                            var tree = db.Comments.Where(x => x.ContentId == row.ContentId).ToList().ToLookup(x => x.ParrentId);
                            var visitedIds = new HashSet<int> { row.Id };
                            var subtree = new List<Comment> { row };
                            for (var index = 0; index < subtree.Count; index++)
                                foreach (var child in tree[subtree[index].Id])
                                    if (visitedIds.Add(child.Id)) subtree.Add(child);
                            subtree.Reverse();
                            db.Comments.RemoveRange(subtree);
                            break;
                    }
                    if (notify && ValidCommentEmail(row.Email) &&
                        string.Equals(ConfigurationManager.AppSettings["AdminCommentNotificationsEnabled"], "true", StringComparison.OrdinalIgnoreCase))
                    {
                        var e = (Func<string, string>)HttpUtility.HtmlEncode;
                        var content = row.Content;
                        var path = content.ContentTypeId == 5 ? "video" : content.ContentTypeId == 7 ? "podcast" : "blog";
                        var link = "https://www.tfshops.com/tfmag/" + path + "/" + row.ContentId + "/" + EditorialSlug(content.PageAddress);
                        var subject = input.Operation == "reply" ? "تایید و پاسخ به نظر شما" : "تایید نظر شما";
                        emailNotice = new IdentityMessage { Destination = row.Email, Subject = subject,
                            Body = e(subject) + "<br />" + (input.Operation == "reply" ? e(input.Message) + "<br />" : "") +
                                   "<a href=\"" + HttpUtility.HtmlAttributeEncode(link) + "\">" + e(content.Title) + "</a>" };
                    }
                    uow.Save();
                    transaction.Commit();
                    id = row.Id;
                }
            }
            catch (FormatException) { return Fail(400); }
            catch (DbUpdateException) { return Fail(409); }
            catch (System.Data.Entity.Validation.DbEntityValidationException) { return Fail(422); }
            var notificationFailed = false;
            if (emailNotice != null)
            {
                try { await new EmailService().SendAsync(emailNotice); }
                catch (Exception) { notificationFailed = true; }
            }
            return Json(new { ok = true, id, notificationFailed });
        }

        private static bool ValidCommentEmail(string email)
        {
            try { return !string.IsNullOrEmpty(email) && new MailAddress(email).Address == email; }
            catch (FormatException) { return false; }
        }

        [HttpGet]
        public async Task<ActionResult> ContentFaqs(int contentId, bool tag = false)
        {
            Response.Cache.SetNoStore();
            var staff = await InteractionStaff(true);
            if (staff == null) return Fail(403);
            if (contentId < 1 || !ModelState.IsValid) return Fail(400);
            using (var uow = new UnitOfWorkClass())
            {
                var title = tag ? uow.context.Tags.Where(x => x.Id == contentId).Select(x => x.TagName).FirstOrDefault()
                    : uow.context.Contents.Where(x => x.Id == contentId).Select(x => x.Title).FirstOrDefault();
                if (title == null) return Fail(404);
                if (tag)
                {
                    var tagFaqs = uow.context.TagFAQs.AsNoTracking().Where(x => x.TagId == contentId)
                        .OrderBy(x => x.DisplaySort).ThenBy(x => x.Id).Select(x => new { x.Id, x.Question, x.Answer, x.DisplaySort }).ToList();
                    return Json(new { title, items = tagFaqs, canCreate = ModulePermission.check(staff.Id, 1, 1),
                        canEdit = ModulePermission.check(staff.Id, 1, 2), canDelete = ModulePermission.check(staff.Id, 1, 3) }, JsonRequestBehavior.AllowGet);
                }
                var items = uow.context.ContentFAQs.AsNoTracking().Where(x => x.ContentId == contentId)
                    .OrderBy(x => x.DisplaySort).ThenBy(x => x.Id).Select(x => new { x.Id, x.Question, x.Answer, x.DisplaySort }).ToList();
                return Json(new { title, items, canCreate = ModulePermission.check(staff.Id, 1, 1),
                    canEdit = ModulePermission.check(staff.Id, 1, 2), canDelete = ModulePermission.check(staff.Id, 1, 3) }, JsonRequestBehavior.AllowGet);
            }
        }

        [HttpPost]
        public async Task<ActionResult> SaveContentFaq(string operation, int contentId, int id = 0, string question = null, string answer = null, int? displaySort = null, bool tag = false)
        {
            Response.Cache.SetNoStore();
            short access;
            switch (operation)
            {
                case "create": access = 1; break;
                case "edit": access = 2; break;
                case "delete": access = 3; break;
                default: return Fail(400);
            }
            if (!ModelState.IsValid || contentId < 1 || access != 1 && id < 1 || displaySort < 0 ||
                access != 3 && (string.IsNullOrWhiteSpace(question) || question.Length > 500 || string.IsNullOrWhiteSpace(answer) || answer.Length > 12000))
                return Fail(400);
            if (await InteractionStaff(true, access) == null) return Fail(403);
            using (var uow = new UnitOfWorkClass())
            {
                var db = uow.context;
                if (tag)
                {
                    if (!db.Tags.Any(x => x.Id == contentId)) return Fail(404);
                    var tagScope = db.TagFAQs.Where(x => x.TagId == contentId);
                    var tagFaq = access == 1 ? new TagFAQ { TagId = contentId } : tagScope.SingleOrDefault(x => x.Id == id);
                    if (tagFaq == null) return Fail(404);
                    if (access == 3) db.TagFAQs.Remove(tagFaq);
                    else
                    {
                        tagFaq.Question = question.Trim(); tagFaq.Answer = answer.Trim();
                        tagFaq.DisplaySort = displaySort ?? (access == 1 ? (tagScope.Max(x => (int?)x.DisplaySort) ?? 0) + 1 : tagFaq.DisplaySort);
                        if (access == 1) db.TagFAQs.Add(tagFaq);
                    }
                    try { uow.Save(); }
                    catch (DbUpdateException) { return Fail(409); }
                    return Json(new { ok = true, id = tagFaq.Id });
                }
                if (!db.Contents.Any(x => x.Id == contentId)) return Fail(404);
                var scope = db.ContentFAQs.Where(x => x.ContentId == contentId);
                var row = access == 1 ? new ContentFAQ { ContentId = contentId } : scope.SingleOrDefault(x => x.Id == id);
                if (row == null) return Fail(404);
                if (access == 3) db.ContentFAQs.Remove(row);
                else
                {
                    row.Question = question.Trim(); row.Answer = answer.Trim();
                    row.DisplaySort = displaySort ?? (access == 1 ? (scope.Max(x => (int?)x.DisplaySort) ?? 0) + 1 : row.DisplaySort);
                    if (access == 1) db.ContentFAQs.Add(row);
                }
                try { uow.Save(); }
                catch (DbUpdateException) { return Fail(409); }
                return Json(new { ok = true, id = row.Id });
            }
        }
    }
}
