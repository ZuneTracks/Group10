# Group10

An independent GroupMe client for Windows 10 Mobile.

Group10 is a native UWP app targeting Windows 10 Mobile build 15063 (Creators Update). It is built entirely on GroupMe's [public developer API](https://dev.groupme.com/docs/v3) and aims to match the GroupMe web app as closely as that API allows. It runs on phones (ARM) and Windows 10 PCs (x64).

> Group10 is not affiliated with GroupMe, Microsoft or any Microsoft subsidiaries.

## Features

**Chats**
- Groups and direct messages together in one chat list, sorted by latest activity
- Read and send messages, and scroll back through older messages
- Share photos from the phone through GroupMe's image service, videos through GroupMe's video service, and other files (up to 50 MB) through GroupMe's file service; tap a shared file to download and open it. On desktop, files can also be dragged onto an open chat to attach them
- Links in messages are tappable; GroupMe share links join the group right in the app (or on GroupMe's website when GroupMe requires a verified device)
- Like and unlike messages, with like counts
- View shared photos (pinch or double-tap to zoom) and play videos in a built-in viewer; open shared locations in Maps
- Sent messages appear immediately, and the open chat refreshes automatically

**Groups and people**
- Create groups, with an optional share link
- Add members to a group
- Leave a group, or delete a group you own
- View a group's members, message them, and (as owner or admin) remove members
- Start a direct message with anyone from your groups, or by tapping a sender's picture in a group chat
- Message requests: accept, delete, or block people who message you for the first time
- Group invitations sent to you in a direct message can be joined or declined right in the chat
- Group owners and admins can approve or deny join requests for groups that require approval
- View and unblock blocked users

**Profile and settings**
- Edit your name, email, zip code and profile photo
- SMS mode for a chosen number of hours
- Light, dark, or match the phone's theme
- Background notifications for new messages (see below)
- Diagnostics and crash reports you can copy or share
- About page with version and privacy policy link

**Phone-friendly layout**
- Single-pane navigation on phones with hardware/software back button support, and a two-pane layout on wider screens
- Every dialog (new group, new direct message, diagnostics) can be cancelled with its Cancel button or the back button

## Notifications

GroupMe's public API has no Windows push notification (WNS) support. Group10 uses two mechanisms instead:

- **While the app is open:** a [Faye](https://dev.groupme.com/tutorials/push) client at `push.groupme.com` delivers live messages. It uses Faye's GET (JSONP) transport with 25-second polls, because GroupMe's gateway times out POSTs and any request longer than 60 seconds. It reconnects with exponential backoff, and the open chat is also refreshed every 15 seconds. If a message arrives while the app is running but off screen, it is shown as a toast and counted on the tile.
- **While the app is closed:** an in-process background task (`BackgroundSync.cs`) runs every 15 minutes when an internet connection is available. It compares each chat's latest message ID with the last one seen and shows a toast for new messages from other people. Tapping the toast opens that chat. Windows decides exactly when the task runs, so notifications may be delayed. It can be turned off in **Profile & settings > Notifications**.
- **Live tile:** the Start tile shows the last message received from a group or person, and its badge counts unread messages in chats you haven't opened since. Opening a chat clears its share of the badge. The tile updates from live messages while the app is open and from the background check while it's closed.
- **Lock screen:** Group10 can be chosen in Settings > Personalization > Lock screen as a quick status app (the unread count next to the Group10 icon) or as the detailed status app (the latest message from the live tile).

Video sending is the first exception to using only the documented API. It uses the video service GroupMe's own apps use (`video.groupme.com`, described in the community [OpenGM docs](https://groupme-js.github.io/GroupMeCommunityDocs/api/uploads/video/)). GroupMe could change it without notice.

File sharing is also undocumented. It uses GroupMe's file service (`file.groupme.com`, described in the community [OpenGM docs](https://groupme-js.github.io/GroupMeCommunityDocs/)) to upload files, look up their names and sizes, and download them. Downloaded files are kept in the app's local cache so Windows can open them, and are deleted on sign-out.

The open chat's push channel (`/group/{id}` or `/direct_message/{a}_{b}`) is also undocumented. Group10 uses it for typing indicators, live edits, deletions and likes, and Seen receipts in direct messages. Opening a direct message sends a read receipt to GroupMe, as GroupMe's own apps do. If GroupMe changes these, the 15-second refresh still keeps chats up to date.

Requests also use undocumented endpoints from GroupMe's own apps (described in the community [OpenGM docs](https://groupme-js.github.io/GroupMeCommunityDocs/)): `chats/{id}/approve` and `DELETE chats/{id}` for message requests, `group_invites/{id}/join` and `/decline` for group invitations, and `groups/{id}/pending_memberships` with `members/{id}/approval` for join requests. GroupMe could change these without notice.

**Continue with Microsoft** sign-in is also undocumented. It mirrors web.groupme.com: Microsoft's sign-in page (`login.microsoftonline.com`, using GroupMe web's Microsoft app ID and `https://web.groupme.com/msa/redirect`) returns a Microsoft token, which is exchanged at `registrations/microsoft` for a GroupMe token. If GroupMe asks to confirm the device, it texts a code through `verifications/{code}/initiate` and `/confirm`. Group10 sends a random device ID that it stores locally. This is needed because GroupMe's OAuth page now uses a reCAPTCHA that the Windows 10 Mobile browser can't complete. The GroupMe account must be linked to a Microsoft account. GroupMe could change these without notice.

**Sign in with phone or email** is also undocumented. It mirrors GroupMe's own apps: the phone number or email and password are posted once over HTTPS to `https://v2.groupme.com/access_tokens` (`grant_type=password`). When GroupMe asks to confirm the device, it texts a 6-digit code through the same `verifications` endpoints, and Group10 repeats the request with the confirmed verification code to receive the access token. The password is held in memory only during sign-in and is never stored or logged.

## Requirements

- Visual Studio 2017 with the Universal Windows Platform workload
- Windows 10 SDK 10.0.15063.0
- A Windows 10 Mobile device on build 15063 or later, or a Windows 10 PC, for testing

## Build

1. Open `Group10.sln` in Visual Studio.
2. Choose a platform: **ARM** for phones, **x64** for PCs.
3. Build and deploy. For a phone, use **Device** with the phone connected over USB and Developer Mode turned on.

From the command line:

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2017\Professional\MSBuild\15.0\Bin\MSBuild.exe' Group10.sln /t:Build /p:Configuration=Release /p:Platform=ARM /p:AppxBundle=Never /restore
```

Release builds are compiled with .NET Native. Runtime directives are in `Group10\Properties\Default.rd.xml`, which must stay a `Content` item in the project.

### Store package

Use **Project > Store > Create App Packages** in Visual Studio. Choose the ARM and x64 platforms in the bundle to produce an `.appxupload` for Partner Center.

### App icons and splash screen

All tile, icon, Store and splash images in `Group10\Assets` are generated by a script (requires Pillow):

```powershell
pip install pillow
python tools\make_assets.py
```

## Configure your own GroupMe app

Group10 ships with a registered GroupMe Client ID. To use your own:

1. Register an application at [GroupMe Developers](https://dev.groupme.com/applications/new) with `https://localhost/` as the callback URL.
2. Put its Client ID in `GroupMeClientId` in `Group10\ClientConfiguration.cs`.

Sign-in uses `WebAuthenticationBroker` with either Microsoft's sign-in page (**Continue with Microsoft**, recommended on phones) or GroupMe's OAuth page (**Continue with GroupMe**), so Group10 never sees the user's password. **Sign in with phone or email** instead sends the password typed in Group10 directly to GroupMe, then asks for the code GroupMe texts; it works for accounts without a linked Microsoft account. GroupMe returns the access token directly to the app, so no client secret is needed.

The "Register" link on GroupMe's OAuth page uses a legacy sign-up form that GroupMe's server answers with "internal error". New users should create an account at [web.groupme.com/signup](https://web.groupme.com/signup) instead; the sign-in screen links there.

## Project layout

| File | Purpose |
|---|---|
| `App.xaml(.cs)` | App startup, theme resources, background task activation, toast launch handling |
| `MainPage.xaml(.cs)` | Sign-in, chat list, conversations, new group/DM and diagnostics panes |
| `ProfilePage.xaml(.cs)` | Profile, SMS mode, blocked users, notifications, appearance, About |
| `GroupMeApiClient.cs` | REST client for `https://api.groupme.com/v3` |
| `JsonReader.cs` | Null-safe JSON parsing of GroupMe responses |
| `Models.cs` | Chat, message, user and member models |
| `PushClient.cs` | Faye client for live messages |
| `BackgroundSync.cs` | 15-minute background message check and toasts |
| `TokenStore.cs` | Access token storage in the Windows PasswordVault |
| `ThemeService.cs` | Light/dark/system theme selection |
| `Diagnostics.cs` | Local crash and error log |
| `AppSession.cs` | Shared signed-in session state |
| `ClientConfiguration.cs` | GroupMe Client ID and callback URL |

## Security and privacy

- The access token is stored in the Windows PasswordVault and sent to GroupMe only in the `X-Access-Token` header over HTTPS.
- Group10 talks directly to GroupMe. There is no Group10 server, analytics or advertising.
- The diagnostics log stays on the device unless you copy or share it, and never contains message text, passwords or tokens.

See the [Group10 Privacy Policy](PRIVACY.md). An HTML copy for GitHub Pages is in [docs/privacy.html](docs/privacy.html).
