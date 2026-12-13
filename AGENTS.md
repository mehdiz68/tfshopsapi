# TFShop backend and database rules

- Active legacy applications in `F:/amigoo/projects/Tfshop`: `SiteAdmin` and `TfScheduler` only. Do not implement storefront features in the legacy ShopCMS.
- Active API: `F:/amigoo/projects/TfShopApi`. The current storefront is the separate Next.js repo at `F:/amigoo/projects/tfnext/tfshop`.
- For new tables or schema changes, update the Domain entities, DataLayer/DbContext mappings, Repository, and Unit of Work. Rely on the project's existing automatic schema update during deployment. Do not use standalone CREATE/ALTER scripts for schema changes.
- Keep corresponding Domain changes synchronized across all active TFShop backend projects, including both backend repositories. Check both worktrees before editing and verify the corresponding data access changes before deployment.
- Payment by link: use this model-first workflow. Do not add a transaction tracking number. Notify the manager only once per order; a link visit is not confirmation of payment.
