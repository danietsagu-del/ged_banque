using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Options;
using ged_banque.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Controllers
{
    // Centre de notifications, commun aux trois rôles. Chaque utilisateur ne voit que les
    // siennes : toutes les opérations passent par l'identifiant de l'employé connecté,
    // jamais par un identifiant fourni par le navigateur.
    [Authorize]
    public class NotificationsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly INotificationService _notifications;
        private readonly ICurrentUser _currentUser;
        private readonly NotificationOptions _options;

        public NotificationsController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            INotificationService notifications, ICurrentUser currentUser,
            IOptions<NotificationOptions> options)
        {
            _context = context;
            _userManager = userManager;
            _notifications = notifications;
            _currentUser = currentUser;
            _options = options.Value;
        }

        public async Task<IActionResult> Index(int page = 1)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject?.EmployeId == null) return Forbid();

            return View(await _notifications.ListerPagineAsync(subject, page, _options.PageSize));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarquerLue(Guid id, int page = 1)
        {
            var employe = await RecupererEmployeCourantAsync();
            if (employe == null) return Forbid();

            await _notifications.MarquerLueAsync(id, employe.Id);
            return RedirectToAction(nameof(Index), new { page }); // stay on the page the user was reading
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarquerToutesLues()
        {
            var employe = await RecupererEmployeCourantAsync();
            if (employe == null) return Forbid();

            await _notifications.MarquerToutesLuesAsync(employe.Id);
            TempData["Message"] = "Toutes vos notifications ont été marquées comme lues.";
            return RedirectToAction(nameof(Index));
        }

        private Task<Employe?> RecupererEmployeCourantAsync() => _currentUser.GetEmployeAsync();
    }
}
