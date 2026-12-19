# Group10 Privacy Policy

**Last updated: December 8, 2026**

Group10 is an independent UWP client for accessing a user's GroupMe account on Windows 10 Mobile. It is not affiliated with, endorsed by, or operated by GroupMe, Microsoft, or any Microsoft subsidiaries.

## Information Group10 accesses

After the user signs in through Microsoft's sign-in page, GroupMe's OAuth page, or with their GroupMe phone number or email and password, Group10 receives a GroupMe access token. Group10 uses that token with the public GroupMe API only to perform actions initiated by the user. These include:

- Reading the user's profile, groups, direct messages, and blocked users.
- Sending messages, photos, and likes, and creating, leaving, and deleting groups.
- Inviting members to groups, and removing members from groups the user manages.
- Accepting, deleting, or blocking message requests; joining or declining group invitations; and approving or denying requests to join groups the user manages.
- Updating the user's profile, profile photo, and SMS mode.
- Blocking and unblocking users.

With **Continue with Microsoft** or **Continue with GroupMe**, Group10 never sees the user's password; it is entered only on Microsoft's or GroupMe's sign-in page. With **Sign in with phone or email**, the phone number or email and password typed in Group10 are sent only to GroupMe over HTTPS; the password is held in memory only during sign-in and is never stored or logged. With **Continue with Microsoft**, Group10 briefly receives a Microsoft access token and sends it only to GroupMe to obtain a GroupMe access token; the Microsoft token is not stored. If GroupMe asks to confirm the device, it texts a code to the phone number on the account, and Group10 sends the code you enter to GroupMe. Group10 also sends GroupMe a random device ID that it stores locally.

Group10 also uses the following Windows features, only when the user chooses to:

- **Contacts:** On phones, the Windows contact picker can be opened when the user adds people to a group. Group10 receives only the name, phone number and email of the contact the user selects, and sends them to GroupMe only when the user adds that person to a group. Group10 does not read, store, or upload the user's address book.
- **Photos:** When the user attaches a photo or changes a profile photo, the selected image is uploaded to GroupMe's image service. Group10 does not otherwise access the user's pictures.
- **Videos:** When the user attaches a video, the selected file is uploaded to GroupMe's video service for processing and sharing. Group10 does not otherwise access the user's videos.
- **Files:** When the user attaches a file, only the selected file is uploaded to GroupMe's file service and shared in that chat. Group10 does not otherwise access the user's documents. When the user taps a shared file, it is downloaded and passed to the Windows app chosen to open it.
- **Maps:** Opening a shared location passes its coordinates to the Windows Maps app.

## Storage and retention

Group10 stores the following data in its private app storage:

- The GroupMe access token in Windows PasswordVault.
- The selected light or dark theme.
- Your GroupMe user ID and the ID of the latest message in each chat, used by the background message check to recognize new messages.
- A local diagnostics log of app errors and events. It may include group and user IDs, the app version, the Windows build, and the device manufacturer and model. It does not contain message text, passwords, or access tokens.
- Shared files the user has opened, in the app's local cache, so Windows can open them. They are deleted on sign-out.

Messages, group details, and images are loaded from GroupMe as needed and are not saved by Group10.

Background message checks: when enabled in Profile & settings (on by default), Windows runs Group10 about every 15 minutes while it is closed. Group10 asks GroupMe for the chat list and any new messages, and shows new messages from other people as Windows notifications on the device. This goes directly between the device and GroupMe, with no Group10 server involved. Notification text stays in the Windows notification center until it is dismissed, the chat is opened, or the user signs out.

Signing out removes the stored access token, the background check data and Group10's notifications, and the session data held in memory. The diagnostics log can be cleared from **Diagnostics & crash reports**. Uninstalling Group10 removes all of its local data. Messages, photos, and profile changes sent to GroupMe remain subject to the user's GroupMe account and the Microsoft Privacy Statement.

## Information sent to third parties

Group10 communicates directly with GroupMe's servers:

- `oauth.groupme.com` for sign-in.
- `login.microsoftonline.com` for **Continue with Microsoft** sign-in, and `api.groupme.com` `registrations/microsoft` and `verifications` endpoints used by GroupMe's own apps to exchange the Microsoft token and confirm the sign-in code.
- `v2.groupme.com` `access_tokens` for **Sign in with phone or email**, the endpoint GroupMe's own apps use for password sign-in.
- `api.groupme.com` for account, group, and message operations.
- `image.groupme.com` for photo uploads.
- `video.groupme.com` for video uploads.
- `file.groupme.com` for file uploads, file names and sizes, and downloads of files the user opens.
- `push.groupme.com` for live message updates and typing indicators. While you type in a chat, Group10 tells the chat members you are typing.
- `api.groupme.com` / `v2.groupme.com` read receipts. Opening a direct message tells the other person you have seen it.
- `api.groupme.com` request endpoints used by GroupMe's own apps. Your answer to a message request, group invitation or join request is sent to GroupMe only when you tap a button.

Profile pictures and shared images are downloaded from GroupMe's image servers.

Group10 does not operate its own server, collect analytics, show advertising, sell personal information, or send GroupMe data to an independent Group10 service. The diagnostics log leaves the device only if the user chooses to copy or share it.

GroupMe is a Microsoft service, so information sent to GroupMe is governed by the [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement). Messages and photos the user sends are visible to the other members of that group or direct conversation.

## Security

Group10 uses the Windows PasswordVault and application-storage facilities available on the supported platform, and sends all GroupMe requests over HTTPS. The access token is sent to GroupMe only in a request header. No client secret is embedded, because GroupMe's sign-in returns the token directly to the app. As with any messaging client, users should protect their device and GroupMe account credentials.

## Changes and contact

This policy may be updated as Group10 changes. The current version is published in this repository. Questions or concerns can be submitted through the [Group10 issue tracker](https://github.com/ZuneTracks/Group10/issues).
