// What the signed-in person may do in the account they're working in. Only for showing the right buttons:
// the API checks every request itself (Day 45), so hiding a button is never the protection.
export const isOwner = (user) => user?.role === 'Owner'
export const canEdit = (user) => user?.role === 'Owner' || user?.role === 'Accountant'