#!/usr/bin/env python3
"""
Generates Strings/he-IL/Resources.resw and Strings/en-US/Resources.resw for the WinUI app.
Single source of truth for UI text: edit the tables below, re-run:  python windows/scripts/generate-resw.py
Hebrew is the default language. Keys:
  - x:Uid entries use "<Uid>.<Property>" (attached properties use the [using:...] syntax)
  - code entries (ILocalizer["Key"]) use the plain key
"""
import os
from xml.sax.saxutils import escape

ROOT = os.path.join(os.path.dirname(__file__), '..', 'src', 'IVRTOP.Dialer.App', 'Strings')
AN = '.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name'
TT = '.[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip'

E = []  # (key, he, en)

def S(key, he, en): E.append((key, he, en))
def text(uid, he, en): S(uid + '.Text', he, en)
def content(uid, he, en): S(uid + '.Content', he, en)
def header(uid, he, en, ph_he=None, ph_en=None):
    S(uid + '.Header', he, en)
    if ph_he: S(uid + '.PlaceholderText', ph_he, ph_en)
def icon(uid, he, en):  # icon-only button: Narrator name + tooltip
    S(uid + AN, he, en); S(uid + TT, he, en)
def card(uid, he, en, d_he=None, d_en=None):
    S(uid + '.Header', he, en)
    if d_he: S(uid + '.Description', d_he, d_en)

# ---------------------------------------------------------------- shell / title bar
S('AppName', 'חייגן אהבת ישראל', 'IVRTOP Dialer')
text('AppTitle', 'חייגן השיחות של אהבת ישראל', 'IVRTOP Dialer')
icon('DndToggle', 'נא לא להפריע', 'Do not disturb')
text('DndLabel', 'נא לא להפריע', 'Do not disturb')
icon('CompactModeButton', 'מעבר לחלון קומפקטי', 'Switch to compact window')
S('EngineProblemBar.Title', 'מנוע השיחות לא הופעל', 'Calling engine not started')
for uid, he, en in [('Nav_Dialer', 'חייגן', 'Dialer'), ('Nav_Contacts', 'אנשי קשר', 'Contacts'), ('Nav_Favorites', 'מועדפים', 'Favorites'),
                    ('Nav_History', 'שיחות אחרונות', 'Recent calls'), ('Nav_Voicemail', 'תא קולי', 'Voicemail'), ('Nav_Extensions', 'שלוחות', 'Extensions'),
                    ('Nav_Accounts', 'חשבונות', 'Accounts'), ('Nav_Diagnostics', 'אבחון', 'Diagnostics')]:
    content(uid, he, en)
S('Status_NoAccounts', 'לא הוגדר חשבון', 'No account set up')
for st, he, en in [('Disabled', 'מושבת', 'Disabled'), ('Unregistered', 'מנותק', 'Disconnected'), ('Resolving', 'מאתר את המרכזייה…', 'Locating the PBX…'),
                   ('Registering', 'מתחבר…', 'Connecting…'), ('Registered', 'מחובר ומוכן לשיחות', 'Connected and ready'),
                   ('AuthFailed', 'פרטי ההתחברות אינם תקינים', 'Invalid sign-in details'), ('Failed', 'לא ניתן להתחבר', 'Cannot connect'),
                   ('Unreachable', 'המרכזייה אינה זמינה – מנסה שוב', 'PBX unreachable – retrying'), ('Revoked', 'הגישה בוטלה', 'Access revoked')]:
    S('Reg_' + st, he, en)
S('Reg_MissingPassword', 'חסרה סיסמה', 'Password missing')

# ---------------------------------------------------------------- dialer
header('Dialer_AccountPicker', 'חיוג באמצעות', 'Call using')
header('Dialer_CallerIdPicker', 'המספר שיוצג לנמען', 'Caller ID shown')
S('Dialer_CallerIdDefault', 'ברירת המחדל של המרכזייה', 'PBX default')
S('Dialer_NumberBox' + AN, 'מספר לחיוג', 'Number to dial')
S('Dialer_NumberBox.PlaceholderText', 'מספר או שלוחה', 'Number or extension')
icon('Dialer_Backspace', 'מחיקה', 'Delete')
icon('Dialer_Call', 'חיוג', 'Call')
text('Dialer_EmergencyNote', 'אין להסתמך על התוכנה לחיוג לשירותי חירום. בחירום חייגו מטלפון רגיל.', 'Do not rely on this app for emergency calls. In an emergency use a regular phone.')
text('Dialer_SuggestionsHeader', 'הצעות', 'Suggestions')
S('Dialer_FromHistory', 'מהשיחות האחרונות', 'From recent calls')
S('Dialer_InvalidPaste', 'הטקסט שהודבק אינו מספר טלפון תקין', 'The pasted text is not a valid phone number')
icon('Compact_Pin', 'תמיד מעל חלונות אחרים', 'Always on top')
icon('Compact_Expand', 'מעבר לחלון מלא', 'Open full window')

# ---------------------------------------------------------------- calls
for k, he, en in [('Calling', 'מחייג…', 'Calling…'), ('Ringing', 'מצלצל…', 'Ringing…'), ('Progress', 'מתקשר…', 'Connecting…'),
                  ('Incoming', 'שיחה נכנסת', 'Incoming call'), ('Connecting', 'מתחבר…', 'Connecting…'), ('OnHold', 'בהמתנה', 'On hold'),
                  ('RemoteHold', 'הצד השני העביר להמתנה', 'Held by the other party'), ('Transferring', 'מעביר…', 'Transferring…'), ('Ending', 'מסיים…', 'Ending…')]:
    S('Call_' + k, he, en)
S('Call_SecureIcon' + AN, 'שיחה מוצפנת', 'Encrypted call')
icon('Call_Decline', 'דחייה', 'Decline'); icon('Call_Silence', 'השתקת צלצול', 'Silence ringer'); icon('Call_Answer', 'מענה', 'Answer')
icon('Call_Mute', 'השתקת מיקרופון', 'Mute microphone'); icon('Call_Hold', 'המתנה', 'Hold'); icon('Call_Keypad', 'מקלדת', 'Keypad')
icon('Call_Transfer', 'העברת שיחה', 'Transfer'); icon('Call_AddCall', 'הוספת שיחה', 'Add call'); icon('Call_Merge', 'מיזוג לשיחת ועידה', 'Merge into conference')
icon('Call_Record', 'הקלטה', 'Record'); icon('Call_Hangup', 'סיום שיחה', 'End call')
text('Call_RecordLabel', 'הקלטה', 'Record')
# A received transfer (REFER): the user chooses; nothing is dialed before ({0} = the number, LTR-isolated in code)
S('Call_TransferRequest', 'התבקשה העברה של השיחה אל {0}', 'Transfer of this call to {0} was requested')
content('Call_TransferAccept', 'מעבר', 'Transfer')
content('Call_TransferDecline', 'להישאר בשיחה', 'Stay on this call')
header('Call_TransferTarget', 'העברה אל', 'Transfer to', 'מספר או שלוחה', 'Number or extension')
content('Call_BlindTransfer', 'העברה ישירה', 'Blind transfer')
content('Call_Consult', 'התייעצות לפני העברה', 'Consult first')
content('Call_CompleteTransfer', 'השלמת ההעברה', 'Complete transfer')
for k, he, en in [('invalid-number', 'המספר אינו תקין', 'Invalid number'), ('no-account', 'לא הוגדר חשבון לחיוג', 'No account configured'),
                  ('outgoing-disabled', 'שיחות יוצאות מושבתות בחשבון זה', 'Outgoing calls are disabled for this account'),
                  ('account-not-ready', 'החשבון עדיין לא מחובר', 'The account is not connected yet'),
                  ('call-not-found', 'השיחה כבר הסתיימה', 'The call has already ended')]:
    S('Error_' + k, he, en)
S('Error_CallAction', 'הפעולה נכשלה', 'Action failed')
S('Error_DialFailed', 'החיוג נכשל', 'Dialing failed')

# ---------------------------------------------------------------- incoming popup
text('Incoming_Header', 'שיחה נכנסת', 'Incoming call')
icon('Incoming_Silence', 'השתקת צלצול', 'Silence'); icon('Incoming_Voicemail', 'הפניה לתא קולי', 'Send to voicemail')
icon('Incoming_Decline', 'דחייה', 'Decline'); icon('Incoming_Answer', 'מענה', 'Answer')
text('Incoming_DeclineText', 'דחייה', 'Decline'); text('Incoming_AnswerText', 'מענה', 'Answer')
S('Incoming_Announcement', 'שיחה נכנסת מ{0} לחשבון {1}', 'Incoming call from {0} on {1}')

# ---------------------------------------------------------------- toasts / tray / notifications
for k, he, en in [('Answer', 'מענה', 'Answer'), ('Decline', 'דחייה', 'Decline'), ('CallBack', 'חיוג חוזר', 'Call back'), ('OpenHistory', 'שיחות אחרונות', 'Recent calls'),
                  ('OpenVoicemail', 'פתיחת התא הקולי', 'Open voicemail'), ('OpenSettings', 'הגדרות חשבון', 'Account settings'), ('Update', 'עדכון', 'Update')]:
    S('Toast_' + k, he, en)
for k, he, en in [('OpenDialer', 'פתיחת החייגן', 'Open dialer'), ('NewCall', 'שיחה חדשה', 'New call'), ('Recent', 'שיחות אחרונות', 'Recent calls'),
                  ('Contacts', 'אנשי קשר', 'Contacts'), ('Accounts', 'חשבונות', 'Accounts'), ('Dnd', 'נא לא להפריע', 'Do not disturb'),
                  ('Reconnect', 'התחברות מחדש', 'Reconnect'), ('Settings', 'הגדרות', 'Settings'), ('Exit', 'יציאה', 'Exit'),
                  ('StillRunning', 'החייגן ממשיך לפעול ברקע ויקבל שיחות.', 'The dialer keeps running in the background and will receive calls.'),
                  ('TipActive', 'בשיחה', 'In a call'), ('TipConnected', 'מחובר', 'Connected'), ('TipConnecting', 'מתחבר…', 'Connecting…'),
                  ('TipDisconnected', 'מנותק', 'Disconnected'), ('TipDnd', 'נא לא להפריע', 'Do not disturb'), ('TipEngineError', 'שגיאת מנוע שיחות', 'Calling engine error'),
                  ('TipIncoming', 'שיחה נכנסת', 'Incoming call'), ('TipMissed', '{0} שיחות שלא נענו', '{0} missed calls')]:
    S('Tray_' + k, he, en)
for k, he, en in [('AccountDisconnected', 'החשבון התנתק', 'Account disconnected'), ('MissedCall', 'שיחה שלא נענתה', 'Missed call'),
                  ('Voicemail', 'הודעה חדשה בתא הקולי', 'New voicemail'), ('VoicemailBody', '{0} הודעות חדשות', '{0} new messages'),
                  ('UpdateAvailable', 'גרסה חדשה זמינה', 'A new version is available')]:
    S('Notify_' + k, he, en)
S('Dnd_Until', 'עד {0}', 'until {0}')

# ---------------------------------------------------------------- accounts
text('Accounts_Title', 'חשבונות', 'Accounts')
icon('Accounts_SetupLink', 'הגדרה באמצעות קישור או קוד', 'Set up with a link or code')
text('Accounts_SetupLinkText', 'הגדרה עם קישור', 'Set up with link')
icon('Accounts_Add', 'הוספת חשבון', 'Add account'); text('Accounts_AddText', 'הוספת חשבון', 'Add account')
text('Accounts_DefaultBadge', 'ברירת מחדל', 'Default')
icon('Accounts_Reconnect', 'התחברות מחדש', 'Reconnect'); icon('Accounts_Edit', 'עריכה', 'Edit'); icon('Accounts_More', 'אפשרויות נוספות', 'More options')
S('Accounts_MakeDefault.Text', 'הגדרה כברירת מחדל', 'Make default')
S('Accounts_ToggleEnabled.Text', 'השבתה / הפעלה', 'Disable / enable')
S('Accounts_Delete.Text', 'מחיקת החשבון', 'Delete account')
text('Accounts_Empty', 'עוד לא הוגדר חשבון. אפשר להתחיל עם קישור ההגדרה שקיבלתם.', 'No account yet. Start with the setup link you received.')
S('Accounts_DeleteConfirmTitle', 'למחוק את החשבון?', 'Delete this account?')

S('AccountEditor.Title', 'חשבון SIP', 'SIP account')
S('AccountEditor.PrimaryButtonText', 'שמירה', 'Save')
S('AccountEditor.CloseButtonText', 'ביטול', 'Cancel')
S('AccountEditor_ManagedInfo.Title', 'חשבון מנוהל', 'Managed account')
S('AccountEditor_ManagedInfo.Message', 'החשבון הוגדר על ידי אהבת ישראל.', 'This account was set up by your provider.')
header('AccountEditor_DisplayName', 'שם תצוגה', 'Display name', 'לדוגמה: הקו של המשרד', 'e.g. Office line')
header('AccountEditor_Domain', 'מרכזייה (דומיין או כתובת שרת)', 'PBX (domain or server address)', 'sip.example.com', 'sip.example.com')
header('AccountEditor_Username', 'שם משתמש / שלוחה', 'Username / extension')
header('AccountEditor_Password', 'סיסמה', 'Password')
content('AccountEditor_Detect', 'בדיקה וזיהוי אוטומטי', 'Test & auto-detect')
S('AccountEditor_DetectLog.Header', 'פרטים טכניים', 'Technical details')
header('AccountEditor_ShowAdvanced', 'הגדרות מתקדמות', 'Advanced settings')
header('AccountEditor_PhoneNumber', 'מספר טלפון', 'Phone number')
header('AccountEditor_AuthUsername', 'שם משתמש לאימות (Auth ID)', 'Authentication username')
header('AccountEditor_Registrar', 'Registrar', 'Registrar')
header('AccountEditor_Port', 'פורט', 'Port')
header('AccountEditor_Proxy', 'Outbound Proxy', 'Outbound proxy')
header('AccountEditor_Realm', 'Realm', 'Realm')
header('AccountEditor_Transport', 'פרוטוקול תעבורה', 'Transport')
header('AccountEditor_Srtp', 'הצפנת שמע (SRTP)', 'Media encryption (SRTP)')
content('AccountEditor_RequireTls', 'לחייב TLS (ללא מעבר לחיבור לא מוצפן)', 'Require TLS (never fall back to unencrypted)')
header('AccountEditor_Expires', 'תוקף רישום (שניות)', 'Registration expiry (s)')
header('AccountEditor_KeepAlive', 'Keep-Alive (שניות)', 'Keep-alive (s)')
header('AccountEditor_Nat', 'NAT', 'NAT')
header('AccountEditor_Dtmf', 'DTMF', 'DTMF')
header('AccountEditor_Ice', 'ICE', 'ICE')
header('AccountEditor_Stun', 'שרתי STUN', 'STUN servers', 'stun.example.com:3478', 'stun.example.com:3478')
header('AccountEditor_Turn', 'שרת TURN', 'TURN server')
header('AccountEditor_TurnUser', 'משתמש TURN', 'TURN username')
header('AccountEditor_TurnPassword', 'סיסמת TURN', 'TURN password')
header('AccountEditor_Voicemail', 'מספר תא קולי', 'Voicemail number', '*97', '*97')
header('AccountEditor_CallerIds', 'מספרים מזוהים לבחירה (מופרדים בפסיק)', 'Caller IDs to choose from (comma separated)',
       'לדוגמה: 035551234, 0722223333', 'e.g. 035551234, 0722223333')
S('AccountEditor_CallerIds.Description', 'המרכזייה מכבדת את הבחירה רק אם הוגדר בה אמון בשלוחה (trust_id_inbound) והמספר שייך לה.',
  'The PBX honours the choice only if it trusts this extension (trust_id_inbound) and owns the number.')
S('Account_CallerIdInvalid', '"{0}" אינו מספר טלפון תקין.', '"{0}" is not a valid phone number.')
header('AccountEditor_DialFormat', 'פורמט חיוג', 'Dial format')
header('AccountEditor_Color', 'צבע מזהה', 'Colour')
header('AccountEditor_AcceptIncoming', 'קבלת שיחות נכנסות', 'Accept incoming calls')
header('AccountEditor_AllowOutgoing', 'ביצוע שיחות יוצאות', 'Allow outgoing calls')
content('AccountEditor_IsDefault', 'חשבון ברירת מחדל', 'Default account')
S('Account_FillRequired', 'יש למלא מרכזייה, שם משתמש וסיסמה', 'Please fill in PBX, username and password')
S('Account_PasswordRequired', 'יש להזין סיסמה', 'Password is required')
S('Account_TlsRequired', 'כאשר נדרש TLS יש לבחור תעבורת TLS', 'Select TLS transport when TLS is required')
for k, he, en in [('username-required', 'שם משתמש חובה', 'Username is required'), ('domain-required', 'כתובת מרכזייה חובה', 'PBX address is required'),
                  ('domain-invalid', 'כתובת המרכזייה אינה תקינה', 'Invalid PBX address'), ('username-invalid', 'שם המשתמש אינו תקין', 'Invalid username'),
                  ('tls-required', 'נדרשת תעבורת TLS', 'TLS transport is required')]:
    S('Account_' + k, he, en)
for k, he, en in [('LocatingServer', 'מאתר את המרכזייה…', 'Locating the PBX…'), ('CheckingConnection', 'בודק את הגדרות החיבור…', 'Checking connection settings…'),
                  ('SigningIn', 'מתחבר לחשבון…', 'Signing in…'), ('Connected', 'החשבון מחובר ומוכן לשיחות', 'Account connected and ready'),
                  ('ServerNotFound', 'המרכזייה לא נמצאה', 'PBX not found'), ('Unreachable', 'לא ניתן להתחבר', 'Cannot connect'),
                  ('BadCredentials', 'פרטי ההתחברות אינם תקינים', 'Invalid sign-in details'),
                  ('TlsRequiredButUnavailable', 'המרכזייה אינה תומכת ב-TLS תקין', 'The PBX does not offer valid TLS'),
                  ('Failed', 'לא ניתן להתחבר', 'Cannot connect')]:
    S('Detect_' + k, he, en)

# ---------------------------------------------------------------- setup with a link
text('Setup_Title', 'ברוכים הבאים לחייגן של אהבת ישראל', 'Welcome to the Ahavat Israel dialer')
text('Setup_Subtitle', 'לחצו על קישור ההגדרה שקיבלתם, או הדביקו אותו כאן. אפשר להוסיף כמה חשבונות לאותו מחשב.', 'Click the setup link you received, or paste it here. You can add several accounts to the same computer.')
header('Setup_CodeBox', 'קישור הגדרה', 'Setup link', 'https://ivr.top/dialer/windows?user=…&pass=…', 'https://ivr.top/dialer/windows?user=…&pass=…')
content('Setup_Submit', 'המשך', 'Continue')
text('Setup_ConfirmTitle', 'להוסיף את החשבונות הבאים למחשב זה?', 'Add these accounts to this computer?')
text('Setup_UpdateBadge', 'עדכון חשבון קיים', 'Updates existing account')
content('Setup_Confirm', 'אישור והתחברות', 'Confirm and connect')
content('Setup_Cancel', 'ביטול', 'Cancel')
S('Setup_SuccessBar.Title', 'הכול מוכן!', 'All set!')
S('Setup_SuccessBar.Message', 'החשבון מחובר. אפשר להתחיל לחייג.', 'Your account is connected. You can start calling.')
content('Setup_ManualAccount', 'הגדרה ידנית', 'Manual setup')
content('Setup_Website', 'ivr.top', 'ivr.top')
for k, he, en in [('TestingConnection', 'בודק חיבור למרכזייה…', 'Testing the connection…'),
                  ('Ready', 'החשבון מחובר ומוכן לשיחות', 'Account connected and ready'),
                  ('SavingAccount', 'מגדיר את {0}…', 'Setting up {0}…'),
                  ('PartiallyConnected', '{0} מתוך {1} חשבונות התחברו. השאר נשמרו ונמשיך לנסות ברקע.', '{0} of {1} accounts connected. The rest were saved and we will keep trying.'),
                  ('SavedButNotConnected', 'החשבון נשמר אך עדיין לא התחבר. נבדוק שוב ברקע.', 'The account was saved but has not connected yet. We will keep trying.'),
                  ('InvalidLink', 'הקישור אינו תקין. ודאו שהעתקתם אותו במלואו.', 'The link is not valid. Make sure you copied all of it.')]:
    S('Setup_' + k, he, en)

# ---------------------------------------------------------------- contacts
text('Contacts_Title', 'אנשי קשר', 'Contacts')
S('Contacts_Add.Label', 'איש קשר חדש', 'New contact'); S('Contacts_Import.Label', 'ייבוא', 'Import'); S('Contacts_Export.Label', 'ייצוא', 'Export')
S('Contacts_Search.PlaceholderText', 'חיפוש לפי שם, מספר, חברה או תגית', 'Search by name, number, company or tag')
icon('Contacts_Call', 'חיוג', 'Call'); icon('Contacts_Edit', 'עריכה', 'Edit'); icon('Contacts_More', 'אפשרויות נוספות', 'More options')
S('Contacts_ToggleFavorite.Text', 'הוספה/הסרה ממועדפים', 'Add/remove favorite'); S('Contacts_Block.Text', 'חסימה', 'Block'); S('Contacts_Delete.Text', 'מחיקה', 'Delete')
text('Contacts_Empty', 'אין אנשי קשר עדיין', 'No contacts yet')
S('Contacts_DeleteConfirmTitle', 'למחוק את איש הקשר?', 'Delete this contact?')
S('Contacts_Imported', 'יובאו {0} אנשי קשר', '{0} contacts imported')
S('Contacts_Exported', 'יוצאו {0} אנשי קשר', '{0} contacts exported')
S('ContactEditor.Title', 'איש קשר', 'Contact'); S('ContactEditor.PrimaryButtonText', 'שמירה', 'Save'); S('ContactEditor.CloseButtonText', 'ביטול', 'Cancel')
header('ContactEditor_FirstName', 'שם פרטי', 'First name'); header('ContactEditor_LastName', 'שם משפחה', 'Last name')
header('ContactEditor_Company', 'חברה', 'Company'); header('ContactEditor_JobTitle', 'תפקיד', 'Job title')
text('ContactEditor_Phones', 'מספרי טלפון', 'Phone numbers'); content('ContactEditor_AddPhone', 'הוספת מספר', 'Add number')
header('ContactEditor_Email', 'דואר אלקטרוני', 'Email'); header('ContactEditor_Sip', 'כתובת SIP', 'SIP address', 'sip:100@pbx.example.com', 'sip:100@pbx.example.com')
header('ContactEditor_Groups', 'קבוצות (מופרדות בפסיק)', 'Groups (comma separated)'); header('ContactEditor_Tags', 'תגיות (מופרדות בפסיק)', 'Tags (comma separated)')
header('ContactEditor_Notes', 'הערות', 'Notes'); content('ContactEditor_Favorite', 'מועדף', 'Favorite')
content('ContactEditor_ChoosePhoto', 'בחירת תמונה…', 'Choose photo…')
content('ContactEditor_RemovePhoto', 'הסרת התמונה', 'Remove photo')
S('ContactEditor_PhotoTooLarge', 'התמונה גדולה מדי (עד 20MB).', 'The picture is too large (up to 20 MB).')
S('ContactEditor_PhotoUnreadable', 'לא ניתן לקרוא את התמונה. בחרו קובץ JPG או PNG.', 'The picture could not be read. Choose a JPG or PNG file.')
for k, he, en in [('Mobile', 'נייד', 'Mobile'), ('Work', 'עבודה', 'Work'), ('Home', 'בית', 'Home'), ('Extension', 'שלוחה', 'Extension'), ('Fax', 'פקס', 'Fax'), ('Other', 'אחר', 'Other')]:
    S('PhoneLabel_' + k, he, en)
text('Favorites_Title', 'מועדפים', 'Favorites'); text('Favorites_Empty', 'סמנו אנשי קשר כמועדפים כדי לחייג אליהם בלחיצה', 'Mark contacts as favorites to call them with one click')

# ---------------------------------------------------------------- history
text('History_Title', 'שיחות אחרונות', 'Recent calls')
S('History_DeleteSelected.Label', 'מחיקת הנבחרים', 'Delete selected'); S('History_Export.Label', 'ייצוא CSV', 'Export CSV')
S('History_Search.PlaceholderText', 'חיפוש לפי שם או מספר', 'Search by name or number')
for k, he, en in [('All', 'הכול', 'All'), ('Missed', 'שלא נענו', 'Missed'), ('Incoming', 'נכנסות', 'Incoming'), ('Outgoing', 'יוצאות', 'Outgoing'), ('Blocked', 'חסומות', 'Blocked')]:
    S(f'History_{k}.Text', he, en)
icon('History_Redial', 'חיוג חוזר', 'Call back'); icon('History_More', 'אפשרויות נוספות', 'More options')
for k, he, en in [('Copy', 'העתקת המספר', 'Copy number'), ('CreateContact', 'יצירת איש קשר', 'Create contact'), ('Details', 'פרטי שיחה', 'Call details'),
                  ('Block', 'חסימת המספר', 'Block number'), ('Delete', 'מחיקה', 'Delete')]:
    S(f'History_{k}.Text', he, en)
text('History_Empty', 'אין שיחות להצגה', 'No calls to show')
S('History_Exported', 'יוצאו {0} שיחות', '{0} calls exported')
for k, he, en in [('Direction', 'כיוון', 'Direction'), ('Outcome', 'תוצאה', 'Outcome'), ('Started', 'התחלה', 'Started'), ('Duration', 'משך', 'Duration'), ('SipStatus', 'קוד SIP', 'SIP status')]:
    S('History_Detail' + k, he, en)
S('Direction_Incoming', 'נכנסת', 'Incoming'); S('Direction_Outgoing', 'יוצאת', 'Outgoing')
for k, he, en in [('Unknown', 'לא ידוע', 'Unknown'), ('Answered', 'נענתה', 'Answered'), ('Missed', 'לא נענתה', 'Missed'), ('Rejected', 'נדחתה', 'Rejected'),
                  ('Cancelled', 'בוטלה', 'Cancelled'), ('Failed', 'נכשלה', 'Failed'), ('Busy', 'תפוס', 'Busy'), ('Blocked', 'נחסמה', 'Blocked'),
                  ('AnsweredElsewhere', 'נענתה במכשיר אחר', 'Answered on another device'), ('Transferred', 'הועברה', 'Transferred'), ('NoAnswer', 'אין מענה', 'No answer')]:
    S('Outcome_' + k, he, en)
S('Block_Added', 'המספר נחסם', 'Number blocked')

# ---------------------------------------------------------------- voicemail / extensions / diagnostics
text('Voicemail_Title', 'תא קולי', 'Voicemail'); text('Voicemail_Mailboxes', 'תיבות קוליות', 'Mailboxes')
text('Voicemail_NewMessages', 'הודעות חדשות', 'new messages'); content('Voicemail_Call', 'חיוג לתא הקולי', 'Call voicemail')
S('Voicemail_ProviderHint.Title', 'האזנה ישירה להודעות', 'Listen in the app')
S('Voicemail_ProviderHint.Message', 'רשימת הודעות והאזנה בתוך התוכנה זמינות בחשבונות IVRTOP מנוהלים. בכל מרכזייה אפשר לחייג לתא הקולי.', 'Message list and playback are available for managed IVRTOP accounts. With any PBX you can call your voicemail.')
icon('Voicemail_CallBack', 'חיוג חוזר', 'Call back'); icon('Voicemail_Delete', 'מחיקה', 'Delete')
text('Extensions_Title', 'שלוחות', 'Extensions')
header('Extensions_Manual', 'שלוחות למעקב (BLF)', 'Extensions to monitor (BLF)', '101, 102, 103', '101, 102, 103')
content('Extensions_Subscribe', 'מעקב', 'Monitor')
icon('Extensions_Call', 'חיוג', 'Call'); icon('Extensions_Transfer', 'העברת השיחה הנוכחית', 'Transfer current call')
text('Extensions_Empty', 'הזינו מספרי שלוחות כדי לראות מי זמין, תפוס או מצלצל. נדרשת תמיכת BLF במרכזייה.', 'Enter extension numbers to see who is available, busy or ringing. Requires BLF support on the PBX.')
for k, he, en in [('Unknown', 'לא ידוע', 'Unknown'), ('Available', 'זמין', 'Available'), ('Busy', 'תפוס', 'Busy'), ('Ringing', 'מצלצל', 'Ringing'), ('Offline', 'לא מחובר', 'Offline'), ('OnHold', 'בהמתנה', 'On hold')]:
    S('Blf_' + k, he, en)
text('Diagnostics_Title', 'אבחון', 'Diagnostics'); content('Diagnostics_Refresh', 'רענון', 'Refresh')
content('Diagnostics_SupportBundle', 'יצירת דוח לתמיכה', 'Create support report')

# ---------------------------------------------------------------- settings
text('Settings_Title', 'הגדרות', 'Settings')
for uid, he, en in [('Settings_General', 'כללי', 'General'), ('Settings_Calls', 'שיחות', 'Calls'), ('Settings_Audio', 'שמע', 'Audio'),
                    ('Settings_Integrations', 'אינטגרציות', 'Integrations'), ('Settings_Privacy', 'פרטיות ואבטחה', 'Privacy & security'), ('Settings_About', 'אודות ותמיכה', 'About & support')]:
    text(uid, he, en)
card('Settings_Language', 'שפה', 'Language', 'השינוי ייכנס לתוקף לאחר הפעלה מחדש', 'Takes effect after restart')
card('Settings_Theme', 'ערכת נושא', 'Theme')
content('Settings_ThemeSystem', 'לפי Windows', 'Use Windows setting'); content('Settings_ThemeLight', 'בהירה', 'Light'); content('Settings_ThemeDark', 'כהה', 'Dark')
card('Settings_StartWithWindows', 'הפעלה עם Windows', 'Start with Windows')
card('Settings_StartMinimized', 'הפעלה ברקע (באזור ההתראות)', 'Start in the background (tray)')
card('Settings_CloseBehavior', 'בלחיצה על X', 'When closing the window')
content('Settings_CloseHide', 'להמשיך לפעול ברקע', 'Keep running in the background'); content('Settings_CloseMinimize', 'למזער', 'Minimize'); content('Settings_CloseExit', 'לצאת מהתוכנה', 'Exit the app')
card('Settings_CompactOnTop', 'החלון הקומפקטי תמיד מעל', 'Compact window always on top')
card('Settings_CallWaiting', 'שיחה ממתינה', 'Call waiting')
card('Settings_IncomingToast', 'התראת Windows לשיחה נכנסת', 'Windows notification for incoming calls')
card('Settings_PopupPosition', 'מיקום חלון שיחה נכנסת', 'Incoming call popup position')
for k, he, en in [('BottomRight', 'למטה מימין', 'Bottom right'), ('BottomLeft', 'למטה משמאל', 'Bottom left'), ('TopRight', 'למעלה מימין', 'Top right'), ('TopLeft', 'למעלה משמאל', 'Top left'), ('Center', 'במרכז', 'Center')]:
    content('Pos_' + k, he, en)
card('Settings_Dnd', 'נא לא להפריע', 'Do not disturb', 'DND מקומי בתוכנה (נפרד מ-DND של Windows ושל המרכזייה)', 'Local in-app DND (separate from Windows and PBX DND)')
card('Settings_DndAction', 'מה לעשות עם שיחות נכנסות', 'What to do with incoming calls')
content('Dnd_Silence', 'השתקת הצלצול', 'Silence the ringer'); content('Dnd_Reject', 'דחיית השיחה', 'Reject the call')
content('Dnd_Voicemail', 'הפניה לתא קולי', 'Send to voicemail'); content('Dnd_Forward', 'הפניה ליעד אחר', 'Forward elsewhere')
card('Settings_DndFavorites', 'לאפשר שיחות ממועדפים', 'Allow calls from favorites')
card('Settings_DndSchedule', 'תזמון שבועי', 'Weekly schedule', 'הפעלה אוטומטית בשעות שלמטה', 'Turn on automatically at the times below')
S('Dnd_Day' + AN, 'יום', 'Day')
header('Dnd_From', 'משעה', 'From'); header('Dnd_To', 'עד שעה', 'To')
icon('Dnd_RemoveWindow', 'הסרת טווח השעות', 'Remove this time range')
content('Dnd_AddWindow', 'הוספת טווח שעות', 'Add a time range')
text('Dnd_OvernightHint', 'שעת סיום מוקדמת משעת ההתחלה נמשכת עד למחרת (לדוגמה 22:00 עד 07:00).',
     'An end time earlier than the start time runs into the next day (for example 22:00 to 07:00).')
for day, he, en in [('Sunday', 'ראשון', 'Sunday'), ('Monday', 'שני', 'Monday'), ('Tuesday', 'שלישי', 'Tuesday'),
                    ('Wednesday', 'רביעי', 'Wednesday'), ('Thursday', 'חמישי', 'Thursday'), ('Friday', 'שישי', 'Friday'),
                    ('Saturday', 'שבת', 'Saturday')]:
    content('Day_' + day, he, en)
card('Settings_Blocking', 'חסימת מספרים', 'Number blocking')
card('Settings_BlockAnonymous', 'חסימת מספרים חסויים', 'Block anonymous callers')
card('Settings_AllowListOnly', 'לקבל שיחות רק מרשימת המורשים', 'Only accept calls from the allow list')
header('Settings_BlockNumber', 'מספר או קידומת', 'Number or prefix')
content('Settings_BlockPrefix', 'קידומת', 'Prefix'); content('Settings_BlockAdd', 'הוספה', 'Add')
card('Settings_AppLock', 'נעילה עם Windows Hello', 'Lock with Windows Hello',
     'החלון ננעל בהפעלה ואחרי 5 דקות שבהן החייגן לא היה בחזית. שיחות נכנסות ממשיכות לצלצל וניתן לענות להן.',
     'The window locks at start and after 5 minutes away from the dialer. Incoming calls still ring and can be answered.')
text('AppLock_Title', 'החייגן נעול', 'The dialer is locked')
text('AppLock_Hint', 'השיחות הנכנסות ממשיכות לצלצל. כדי לראות אנשי קשר, היסטוריה והגדרות יש לבטל את הנעילה.',
     'Incoming calls still ring. Unlock to see contacts, history and settings.')
content('AppLock_Unlock', 'ביטול נעילה', 'Unlock')
S('AppLock_Prompt', 'אימות לפתיחת חייגן אהבת ישראל', 'Verify to open the IVRTOP Dialer')
S('AppLock_NotVerified', 'האימות לא הושלם. נסו שוב.', 'Verification was not completed. Try again.')
S('AppLock_HelloMissing', 'Windows Hello אינו מוגדר במחשב (הגדרות Windows > חשבונות > אפשרויות כניסה), ולכן הנעילה לא פעילה.',
  'Windows Hello is not set up on this PC (Windows Settings > Accounts > Sign-in options), so the lock is not active.')
card('Settings_Hotkeys', 'קיצורי מקלדת', 'Keyboard shortcuts', 'פועלים בכל מקום ב-Windows, גם כשהחייגן ממוזער',
     'Work anywhere in Windows, even when the dialer is minimized')
for k, he, en in [('OpenDialer', 'פתיחת החייגן', 'Open the dialer'), ('DialClipboard', 'חיוג למספר שהועתק', 'Dial the copied number'),
                  ('Answer', 'מענה לשיחה נכנסת', 'Answer an incoming call'), ('Hangup', 'ניתוק השיחה', 'Hang up the call'),
                  ('ToggleMute', 'השתקה / ביטול השתקה', 'Mute / unmute'), ('ToggleDnd', 'נא לא להפריע: הפעלה / כיבוי', 'Do not disturb on / off')]:
    S('Hotkey_' + k, he, en)
S('Hotkey_Change' + TT, 'לחצו כדי לשנות, ואז הקישו את צירוף המקשים החדש', 'Click to change, then press the new key combination')
S('Hotkey_Enabled' + AN, 'הקיצור פעיל', 'Shortcut on')
S('Hotkey_PressKeys', 'הקישו צירוף מקשים…', 'Press a key combination…')
S('Hotkey_InUse', 'צירוף המקשים תפוס על ידי תוכנה אחרת. בחרו צירוף אחר.', 'Another application already uses this combination. Choose another one.')
S('Hotkey_Conflict', 'הצירוף כבר משמש עבור "{0}".', 'This combination is already used for "{0}".')
S('Hotkey_Invalid', 'צירוף לא תקין: יש לכלול Ctrl או Alt ואות, ספרה או מקש F.', 'Not a valid combination: include Ctrl or Alt and a letter, digit or F key.')
content('Hotkey_RestoreDefaults', 'שחזור ברירת המחדל', 'Restore defaults')
text('Hotkey_Hint', 'Esc מבטל את ההקלטה.', 'Esc cancels the recording.')
card('Settings_Microphone', 'מיקרופון', 'Microphone'); S('Settings_MicLevel' + AN, 'עוצמת המיקרופון', 'Microphone level')
card('Settings_Speaker', 'רמקול / אוזניות לשיחה', 'Call speaker / headset')
card('Settings_Ringer', 'התקן צלצול', 'Ringing device', 'לדוגמה: צלצול ברמקולים, שיחה באוזניות', 'e.g. ring on speakers, talk on the headset')
card('Settings_RingBoth', 'צלצול גם באוזניות', 'Also ring on the headset')
card('Settings_RingerVolume', 'עוצמת צלצול', 'Ringer volume')
card('Settings_EchoCancel', 'ביטול הד', 'Echo cancellation')
card('Settings_NoiseSuppression', 'סינון רעשים', 'Noise suppression')
card('Settings_Agc', 'כיוון עוצמה אוטומטי', 'Automatic gain control')
card('Settings_KeypadTones', 'צלילי מקשים', 'Keypad tones')
card('Settings_AudioTest', 'בדיקת שמע', 'Audio test')
content('Settings_TestRinger', 'בדיקת צלצול', 'Test ringer'); content('Settings_TestEcho', 'בדיקת מיקרופון ורמקול (הד)', 'Mic & speaker echo test')
card('Settings_ClickToCall', 'חיוג בלחיצה (tel:, sip:, callto:)', 'Click to call (tel:, sip:, callto:)', 'בחרו את החייגן כאפליקציית ברירת המחדל בהגדרות Windows', 'Choose the dialer as default app in Windows Settings')
content('Settings_OpenDefaultApps', 'פתיחת אפליקציות ברירת מחדל', 'Open default apps')
card('Settings_Crm', 'CRM ו-Webhooks', 'CRM & webhooks')
header('Settings_CrmTrigger', 'פתיחת כרטיס לקוח', 'Open customer card')
content('Crm_Never', 'לעולם לא', 'Never'); content('Crm_OnRinging', 'בזמן צלצול', 'While ringing'); content('Crm_OnAnswer', 'במענה', 'On answer')
header('Settings_CrmUrl', 'תבנית כתובת', 'URL template', 'https://crm.example.com/search?phone={caller}', 'https://crm.example.com/search?phone={caller}')
header('Settings_CrmHosts', 'דומיינים מורשים', 'Allowed hosts', 'crm.example.com, *.example.org', 'crm.example.com, *.example.org')
header('Settings_WebhookUrl', 'כתובת Webhook', 'Webhook URL'); header('Settings_WebhookSecret', 'סוד חתימה (HMAC)', 'Signing secret (HMAC)')
content('Settings_WebhookStart', 'בתחילת שיחה', 'On call start'); content('Settings_WebhookEnd', 'בסיום שיחה', 'On call end')
content('Common_SaveButton', 'שמירה', 'Save')
for k, he, en in [('unknown-variable', 'משתנה לא מוכר בתבנית', 'Unknown variable in template'), ('malformed', 'הכתובת אינה תקינה', 'Malformed URL'),
                  ('https-required', 'נדרשת כתובת https', 'https is required'), ('userinfo-not-allowed', 'אין לכלול שם משתמש/סיסמה בכתובת', 'Credentials in the URL are not allowed'),
                  ('host-not-allowed', 'הדומיין אינו ברשימת המורשים', 'Host is not in the allowed list')]:
    S('Crm_' + k, he, en)
card('Settings_LocalApi', 'API מקומי לתוכנות אחרות', 'Local API for other apps', 'Named Pipe למשתמש הנוכחי בלבד. כל תוכנה דורשת את אישורכם.', 'Named pipe, current user only. Every app needs your approval.')
content('Settings_RevokeClient', 'ביטול הרשאה', 'Revoke')
card('Settings_Headsets', 'שליטה מהאוזניות (מענה, ניתוק, השתקה)', 'Headset call control (answer, hang up, mute)')
card('Settings_ClearHistory', 'מחיקת היסטוריית שיחות', 'Clear call history'); content('Settings_ClearHistoryButton', 'מחיקה', 'Clear')
card('Settings_DeleteAll', 'מחיקת כל הנתונים שלי', 'Delete all my data', 'חשבונות, סיסמאות, אנשי קשר, היסטוריה והגדרות', 'Accounts, passwords, contacts, history and settings')
content('Settings_DeleteAllButton', 'מחיקה מלאה', 'Delete everything')
S('Settings_DeleteAllConfirmTitle', 'למחוק את כל הנתונים?', 'Delete all data?')
S('Settings_DeleteAllConfirmBody', 'כל החשבונות, הסיסמאות, אנשי הקשר וההיסטוריה יימחקו מהמחשב והתוכנה תיסגר. לא ניתן לבטל פעולה זו.', 'All accounts, passwords, contacts and history will be removed from this PC and the app will close. This cannot be undone.')
card('Settings_AboutCard', 'חייגן השיחות של אהבת ישראל', 'IVRTOP Dialer')
card('Settings_Updates', 'עדכוני תוכנה', 'Software updates')
content('Settings_CheckUpdates', 'בדיקת עדכונים', 'Check for updates'); content('Settings_InstallUpdate', 'התקנה', 'Install')
card('Settings_BetaChannel', 'ערוץ בטא', 'Beta channel'); card('Settings_AutoUpdate', 'התקנת עדכונים אוטומטית', 'Install updates automatically')
card('Settings_Logs', 'קובצי יומן', 'Log files'); content('Settings_OpenLogs', 'פתיחת התיקייה', 'Open folder')
card('Settings_Licenses', 'רישיונות צד שלישי', 'Third-party licenses')
card('Settings_Website', 'אתר אהבת ישראל – ivr.top', 'Ahavat Israel website – ivr.top', 'תמיכה טכנית ופתרונות תקשורת', 'Support and communication solutions')
S('Settings_RestartForLanguage', 'שינוי השפה ייכנס לתוקף לאחר הפעלה מחדש של התוכנה', 'The language change takes effect after restarting the app')
S('Audio_SystemDefault', 'ברירת המחדל של Windows', 'Windows default')
for k, he, en in [('NotSupported', 'העדכונים מנוהלים על ידי Microsoft Store / App Installer', 'Updates are managed by the Store / App Installer'),
                  ('Checking', 'בודק…', 'Checking…'), ('UpToDate', 'התוכנה מעודכנת', 'You are up to date'), ('Available', 'גרסה {0} זמינה', 'Version {0} is available'),
                  ('Downloading', 'מוריד…', 'Downloading…'), ('DeferredActiveCall', 'העדכון יותקן לאחר סיום השיחה', 'The update will install after the call ends')]:
    S('Update_' + k, he, en)

# ---------------------------------------------------------------- local api / common
S('LocalApi_ApproveTitle', 'תוכנה מבקשת גישה לחייגן', 'An app requests access to the dialer')
S('LocalApi_ApproveBody', '"{0}" מבקשת להתחבר לחייגן כדי לחייג ולקבל אירועי שיחות. לאשר?', '"{0}" wants to connect to the dialer to place calls and receive call events. Allow?')
S('LocalApi_AllowAutoDial', 'לאפשר חיוג אוטומטי ללא אישור נוסף', 'Allow automatic dialing without further confirmation')
for k, he, en in [('Allow', 'אישור', 'Allow'), ('Deny', 'דחייה', 'Deny'), ('Cancel', 'ביטול', 'Cancel'), ('Close', 'סגירה', 'Close'), ('Delete', 'מחיקה', 'Delete'),
                  ('Copied', 'הועתק', 'Copied'), ('Saved', 'נשמר', 'Saved'), ('Done', 'בוצע', 'Done')]:
    S('Common_' + k, he, en)


# ---------------------------------------------------------------- macOS app (mac/App/Resources/*.xcstrings)
# Same table, so both apps say the same thing. mac(key, he, en) adds a Mac string; mac(key, win='WindowsKey') reuses a
# Windows entry. "{0}" placeholders become "%1$@" in the .xcstrings files. Not written to the .resw files.
MAC = []        # (key, he, en)
MAC_PLIST = []  # (Info.plist key, he, en)

def mac(key, he=None, en=None, win=None):
    if win is not None:
        hits = [e for e in E if e[0] == win]
        if not hits:
            raise SystemExit(f'mac(): unknown Windows key {win}')
        he, en = hits[-1][1], hits[-1][2]
    MAC.append((key, he, en))

for k in ['AppName', 'Status_NoAccounts', 'Reg_MissingPassword', 'Dialer_FromHistory', 'Dialer_InvalidPaste',
          'Incoming_Announcement', 'Setup_InvalidLink', 'Setup_Ready', 'Setup_SavedButNotConnected', 'Common_Cancel', 'Common_Close',
          'Common_Delete', 'EngineProblemBar.Title', 'Setup_SuccessBar.Title', 'Setup_SuccessBar.Message']:
    mac(k, win=k)
for st in ['Disabled', 'Unregistered', 'Registering', 'Registered', 'AuthFailed', 'Failed', 'Unreachable']:
    mac('Reg_' + st, win='Reg_' + st)
for st in ['Calling', 'Ringing', 'Progress', 'Incoming', 'Connecting', 'OnHold', 'RemoteHold', 'Transferring', 'Ending']:
    mac('Call_' + st, win='Call_' + st)
for k, win in [('AppTitle', 'AppTitle.Text'), ('Dialer_Number', 'Dialer_NumberBox' + AN), ('Dialer_Placeholder', 'Dialer_NumberBox.PlaceholderText'),
               ('Dialer_Call', 'Dialer_Call' + AN), ('Dialer_Backspace', 'Dialer_Backspace' + AN),
               ('Dialer_EmergencyNote', 'Dialer_EmergencyNote.Text'), ('Call_Answer', 'Incoming_AnswerText.Text'),
               ('Call_Decline', 'Incoming_DeclineText.Text'), ('Call_Hangup', 'Call_Hangup' + AN), ('Call_Mute', 'Call_Mute' + AN),
               ('Call_Hold', 'Call_Hold' + AN), ('Call_Keypad', 'Call_Keypad' + AN), ('Setup_Title', 'Setup_Title.Text'),
               ('Setup_ConfirmTitle', 'Setup_ConfirmTitle.Text'), ('Setup_UpdateBadge', 'Setup_UpdateBadge.Text'),
               ('Setup_Confirm', 'Setup_Confirm.Content'), ('Setup_Submit', 'Setup_Submit.Content'), ('Setup_CodeBox', 'Setup_CodeBox.Header'),
               ('Menu_OpenDialer', 'Tray_OpenDialer'), ('Menu_Reconnect', 'Tray_Reconnect'), ('Menu_Accounts', 'Tray_Accounts'),
               ('Menu_Exit', 'Tray_Exit'), ('Menu_StillRunning', 'Tray_StillRunning')]:
    mac(k, win=win)
mac('Setup_Subtitle_Mac', 'לחצו על קישור ההגדרה שקיבלתם, או הדביקו אותו כאן. אפשר להוסיף כמה חשבונות לאותו מחשב.',
    'Click the setup link you received, or paste it here. You can add several accounts to the same Mac.')
mac('Setup_Placeholder_Mac', 'https://ivr.top/dialer/mac?user=…&pass=…', 'https://ivr.top/dialer/mac?user=…&pass=…')
mac('Call_Active', 'בשיחה', 'In call')
mac('Call_Muted', 'המיקרופון מושתק', 'Microphone muted')
mac('Call_Resume', 'חזרה לשיחה', 'Resume')
mac('Call_Unmute', 'ביטול השתקה', 'Unmute')
mac('Call_Ended', 'השיחה הסתיימה', 'Call ended')
mac('Dialer_NoRegisteredAccount', 'אין חשבון מחובר. בדקו את החיבור לאינטרנט ואת פרטי החשבון.', 'No connected account. Check the internet connection and the account details.')
mac('Accounts_Connect', 'התחברות', 'Connect')
mac('Accounts_Disconnect', 'התנתקות', 'Disconnect')
mac('Accounts_AuthStopped', 'ההתחברות נעצרה אחרי שתי שגיאות סיסמה, כדי שהמרכזייה לא תחסום את המחשב. בדקו את הפרטים ולחצו "התחברות".',
    'Sign-in stopped after two password errors so the PBX does not block this Mac. Check the details and press "Connect".')
mac('Setup_Received', 'התקבל קישור הגדרה', 'Setup link received')
mac('Call_CallBack', win='Toast_CallBack')
mac('Notify_MissedCall', win='Notify_MissedCall')
# Settings window
for k, win in [('Menu_Settings', 'Tray_Settings'), ('Settings_General', 'Settings_General.Text'), ('Settings_Audio', 'Settings_Audio.Text'),
               ('Settings_Microphone', 'Settings_Microphone.Header'), ('Settings_Speaker', 'Settings_Speaker.Header'),
               ('Settings_Ringer', 'Settings_Ringer.Header'), ('Settings_RingerHint', 'Settings_Ringer.Description'),
               ('Settings_RingerVolume', 'Settings_RingerVolume.Header'), ('Settings_KeypadTones', 'Settings_KeypadTones.Header'),
               ('Settings_TestRinger', 'Settings_TestRinger.Content'), ('Settings_ClickToCall', 'Settings_ClickToCall.Header')]:
    mac(k, win=win)
mac('Audio_SystemDefault_Mac', 'ברירת המחדל של macOS', 'macOS default')
mac('Audio_Disconnected', 'לא מחובר כרגע', 'Not connected now')
mac('Settings_Ringtone', 'צלצול', 'Ringtone')
for rid, he, en in [('default', 'IVRTOP קלאסי', 'IVRTOP Classic'), ('soft', 'צליל רך', 'Soft Chime'), ('pulse', 'פולס עסקי', 'Business Pulse'),
                    ('call-waiting', 'שיחה ממתינה', 'Call waiting')]:
    mac('Ringtone_' + rid, he, en)   # ids: ToneSynth.ringtoneIds
mac('Settings_StartAtLogin', 'הפעלה עם הכניסה למחשב', 'Open at login')
mac('Settings_LoginNeedsApproval', 'צריך לאשר את ההפעלה בהגדרות המערכת, בפריטי ההתחברות.', 'Approve it in System Settings, under Login Items.')
mac('Settings_OpenSystemSettings', 'פתיחת הגדרות המערכת', 'Open System Settings')
mac('Settings_MakeDefault', 'הגדרה כברירת מחדל', 'Make default')
mac('Settings_IsDefault', 'החייגן הוא ברירת המחדל', 'The dialer is the default')
# Recent calls
for k, win in [('Nav_Dialer', 'Nav_Dialer.Content'), ('Nav_History', 'Nav_History.Content'), ('History_All', 'History_All.Text'),
               ('History_Missed', 'History_Missed.Text'), ('History_Incoming', 'History_Incoming.Text'),
               ('History_Outgoing', 'History_Outgoing.Text'), ('History_Search', 'History_Search.PlaceholderText'),
               ('History_Redial', 'History_Redial' + AN), ('History_Copy', 'History_Copy.Text'), ('History_Delete', 'History_Delete.Text'),
               ('History_Empty', 'History_Empty.Text'), ('Direction_Incoming', 'Direction_Incoming'), ('Direction_Outgoing', 'Direction_Outgoing'),
               ('Settings_Privacy', 'Settings_Privacy.Text'), ('Settings_ClearHistory', 'Settings_ClearHistory.Header'),
               ('Settings_ClearHistoryButton', 'Settings_ClearHistoryButton.Content')]:
    mac(k, win=win)
for k in ['Unknown', 'Answered', 'Missed', 'Rejected', 'Cancelled', 'Failed', 'Busy', 'Blocked', 'AnsweredElsewhere', 'Transferred', 'NoAnswer']:
    mac('Outcome_' + k, win='Outcome_' + k)   # CallOutcome raw values
# Transport auto-detection at setup (DetectionStage raw values)
for k in ['LocatingServer', 'CheckingConnection', 'SigningIn', 'Connected', 'ServerNotFound', 'Unreachable', 'BadCredentials',
          'TlsRequiredButUnavailable', 'Failed']:
    mac('Detect_' + k, win='Detect_' + k)
# Do not disturb and number blocking (IncomingCallPolicy)
for k, win in [('Dnd_Label', 'DndLabel.Text'), ('Dnd_Until', 'Dnd_Until'), ('Settings_Dnd', 'Settings_Dnd.Header'),
               ('Settings_DndAction', 'Settings_DndAction.Header'), ('Dnd_Silence', 'Dnd_Silence.Content'),
               ('Dnd_Reject', 'Dnd_Reject.Content'), ('Settings_DndSchedule', 'Settings_DndSchedule.Header'),
               ('Settings_Blocking', 'Settings_Blocking.Header'), ('Settings_BlockAnonymous', 'Settings_BlockAnonymous.Header'),
               ('Settings_AllowListOnly', 'Settings_AllowListOnly.Header'), ('Settings_BlockNumber', 'Settings_BlockNumber.Header'),
               ('Settings_BlockPrefix', 'Settings_BlockPrefix.Content'), ('Settings_BlockAdd', 'Settings_BlockAdd.Content'),
               ('History_Block', 'History_Block.Text'), ('Block_Added', 'Block_Added')]:
    mac(k, win=win)
mac('Settings_DndHint_Mac', 'נא לא להפריע של החייגן, נפרד ממצב הריכוז של macOS ומ-DND של המרכזייה.',
    "The dialer's own Do not disturb, separate from macOS Focus and from PBX DND.")
mac('Dnd_Now', 'נא לא להפריע עכשיו', 'Do not disturb now')
mac('Dnd_For1Hour', 'לשעה', 'For 1 hour')
mac('Dnd_For3Hours', 'לשלוש שעות', 'For 3 hours')
mac('Dnd_UntilOff', 'עד שאכבה', 'Until I turn it off')
mac('Dnd_TurnOff', 'כיבוי נא לא להפריע', 'Turn off Do not disturb')
mac('Dnd_ScheduledNow', 'פעיל עכשיו לפי התזמון', 'On now by the schedule')
mac('Dnd_SilenceHint_Mac', 'השיחה מופיעה בחלון החייגן ובשיחות האחרונות, בלי צלצול ובלי התראה.',
    'The call shows in the dialer window and in Recent calls, without a ring or a notification.')
mac('Dnd_RepeatCaller', 'שיחה חוזרת מאותו מספר תוך', 'Let a number through if it calls again within')
mac('Dnd_RepeatOff', 'לא', 'Never')
mac('Dnd_Minutes', '{0} דקות', '{0} minutes')
mac('Dnd_ScheduleOn', win='Settings_DndSchedule.Description')
mac('Dnd_From', win='Dnd_From.Header')
mac('Dnd_To', win='Dnd_To.Header')
mac('Dnd_AddWindow', win='Dnd_AddWindow.Content')
mac('Dnd_OvernightHint', win='Dnd_OvernightHint.Text')
for day in ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']:
    mac('Day_' + day, win='Day_' + day + '.Content')   # Weekday raw values
mac('Block_Exact', 'מספר מדויק', 'Exact number')
mac('Block_Anonymous', 'מספר חסוי', 'Anonymous caller')
mac('Block_IsAllow', 'מורשה (רשימת המורשים)', 'Allowed (allow list)')
mac('Block_Allowed', 'מורשה', 'Allowed')
mac('Block_Blocked', 'חסום', 'Blocked')
mac('Block_Invalid', 'זה לא נראה כמו מספר טלפון.', 'That does not look like a phone number.')
mac('Block_Empty', 'אין עדיין מספרים ברשימה', 'No numbers on the list yet')
mac('Block_AllowListHint', 'במצב הזה רק מספרים שסומנו כמורשים יכולים להתקשר.', 'In this mode only numbers marked as allowed can call.')
mac('History_Unblock', 'ביטול החסימה', 'Unblock number')
# Contacts (contacts.json)
for k, win in [('Nav_Contacts', 'Nav_Contacts.Content'), ('Contacts_Search', 'Contacts_Search.PlaceholderText'),
               ('Contacts_Add', 'Contacts_Add.Label'), ('Contacts_Empty', 'Contacts_Empty.Text'),
               ('Contacts_DeleteConfirmTitle', 'Contacts_DeleteConfirmTitle'), ('Contacts_Delete', 'Contacts_Delete.Text'),
               ('Contacts_Call', 'Contacts_Call' + AN), ('Contacts_Edit', 'Contacts_Edit' + AN),
               ('Contacts_ToggleFavorite', 'Contacts_ToggleFavorite.Text'), ('ContactEditor', 'ContactEditor.Title'),
               ('ContactEditor_Save', 'ContactEditor.PrimaryButtonText'), ('ContactEditor_FirstName', 'ContactEditor_FirstName.Header'),
               ('ContactEditor_LastName', 'ContactEditor_LastName.Header'), ('ContactEditor_Company', 'ContactEditor_Company.Header'),
               ('ContactEditor_Phones', 'ContactEditor_Phones.Text'), ('ContactEditor_AddPhone', 'ContactEditor_AddPhone.Content'),
               ('ContactEditor_Email', 'ContactEditor_Email.Header'), ('ContactEditor_Notes', 'ContactEditor_Notes.Header'),
               ('ContactEditor_Favorite', 'ContactEditor_Favorite.Content'), ('History_CreateContact', 'History_CreateContact.Text'),
               ('Settings_DndFavorites', 'Settings_DndFavorites.Header')]:
    mac(k, win=win)
for k in ['Mobile', 'Work', 'Home', 'Extension', 'Fax', 'Other']:
    mac('PhoneLabel_' + k, win='PhoneLabel_' + k)   # PhoneLabel raw values
mac('Contacts_Invalid', 'צריך שם, חברה או מספר טלפון.', 'Add a name, a company or a phone number.')
for k, win in [('ContactEditor_ChoosePhoto', 'ContactEditor_ChoosePhoto.Content'), ('ContactEditor_RemovePhoto', 'ContactEditor_RemovePhoto.Content'),
               ('ContactEditor_PhotoTooLarge', 'ContactEditor_PhotoTooLarge'), ('ContactEditor_PhotoUnreadable', 'ContactEditor_PhotoUnreadable')]:
    mac(k, win=win)   # contact photos (ContactPhotos.swift)
# Contact import / export (vCard, CSV) and the history CSV
for k, win in [('Contacts_Import', 'Contacts_Import.Label'), ('Contacts_Export', 'Contacts_Export.Label'),
               ('Contacts_Imported', 'Contacts_Imported'), ('Contacts_Exported', 'Contacts_Exported'),
               ('History_Export', 'History_Export.Label'), ('History_Exported', 'History_Exported')]:
    mac(k, win=win)
# Blind transfer (REFER) in a call
for k, win in [('Call_Transfer', 'Call_Transfer' + AN), ('Call_TransferTarget', 'Call_TransferTarget.Header'),
               ('Call_TransferPlaceholder', 'Call_TransferTarget.PlaceholderText'),
               ('Call_BlindTransfer', 'Call_BlindTransfer.Content'), ('Call_TransferInvalid', 'Error_invalid-number')]:
    mac(k, win=win)
# BLF: the Extensions page
for k, win in [('Nav_Extensions', 'Nav_Extensions.Content'), ('Extensions_Manual', 'Extensions_Manual.Header'),
               ('Extensions_Placeholder', 'Extensions_Manual.PlaceholderText'), ('Extensions_Subscribe', 'Extensions_Subscribe.Content'),
               ('Extensions_Call', 'Extensions_Call' + AN), ('Extensions_Transfer', 'Extensions_Transfer' + AN),
               ('Extensions_Empty', 'Extensions_Empty.Text')]:
    mac(k, win=win)
for k in ['Unknown', 'Available', 'Busy', 'Ringing', 'Offline', 'OnHold']:
    mac('Blf_' + k, win='Blf_' + k)   # BlfState raw values
mac('Extensions_Skipped', 'חלק מהערכים אינם מספרי שלוחות ולא נוספו (מותר: ספרות, אותיות באנגלית ו-* # - _ .).',
    'Some entries are not extension numbers and were not added (allowed: digits, English letters and * # - _ .).')
# MWI: new voicemail count per account and its notification
for k, win in [('Voicemail_Title', 'Voicemail_Title.Text'), ('Voicemail_NewMessages', 'Voicemail_NewMessages.Text'),
               ('Notify_Voicemail', 'Notify_Voicemail'), ('Notify_VoicemailBody', 'Notify_VoicemailBody')]:
    mac(k, win=win)
# Account editor (name, phone number, voicemail number, dial format) and "Call voicemail"
for k, win in [('AccountEditor.Title', 'AccountEditor.Title'), ('AccountEditor.PrimaryButtonText', 'AccountEditor.PrimaryButtonText'),
               ('AccountEditor_DisplayName', 'AccountEditor_DisplayName.Header'),
               ('AccountEditor_DisplayName.PlaceholderText', 'AccountEditor_DisplayName.PlaceholderText'),
               ('AccountEditor_PhoneNumber', 'AccountEditor_PhoneNumber.Header'), ('AccountEditor_Voicemail', 'AccountEditor_Voicemail.Header'),
               ('AccountEditor_DialFormat', 'AccountEditor_DialFormat.Header'), ('Accounts_Edit', 'Accounts_Edit' + TT),
               ('Voicemail_Call', 'Voicemail_Call.Content')]:
    mac(k, win=win)
mac('DialFormat_AsTyped', 'כפי שהוקלד', 'As typed')
mac('DialFormat_IsraeliLocal', 'מספר ישראלי מקומי (050…)', 'Israeli local number (050…)')
mac('DialFormat_E164', 'פורמט בינלאומי (‎+972…)', 'International format (+972…)')
mac('AccountEditor_InvalidPhone', 'מספר הטלפון אינו תקין.', 'The phone number is not valid.')
mac('AccountEditor_InvalidVoicemail', 'מספר התא הקולי אינו תקין (לדוגמה: ‎*97).', 'The voicemail number is not valid (for example: *97).')
# Redirect (302): DND "send to voicemail" / "forward", and "send to voicemail" on a ringing call
for k, win in [('Dnd_Voicemail', 'Dnd_Voicemail.Content'), ('Dnd_Forward', 'Dnd_Forward.Content'),
               ('Incoming_Voicemail', 'Incoming_Voicemail' + AN)]:
    mac(k, win=win)
mac('Dnd_ForwardTo', 'מספר להפניה', 'Forward to')
mac('Dnd_VoicemailHint_Mac', 'השיחה מופנית לתא הקולי של החשבון ונרשמת בשיחות האחרונות. בלי מספר תא קולי (עריכת החשבון), השיחה רק מושתקת.',
    "The call goes to the account's voicemail and is listed in Recent calls. Without a voicemail number (Edit account), the call is only silenced.")
mac('Dnd_ForwardHint_Mac', 'השיחה מופנית למספר הזה ונרשמת בשיחות האחרונות. המרכזייה צריכה לאפשר הפניה. בלי מספר, השיחה רק מושתקת.',
    'The call goes to this number and is listed in Recent calls. The PBX must allow redirects. Without a number, the call is only silenced.')
mac('Dnd_ForwardInvalid', 'זה לא נראה כמו מספר טלפון או שלוחה.', 'That does not look like a phone number or an extension.')
# Call waiting: a second call during a call (hold and answer, end and answer, switch between two calls)
mac('Settings_CallWaiting', win='Settings_CallWaiting.Header')
mac('Settings_CallWaitingHint_Mac', 'בזמן שיחה, שיחה נוספת מצלצלת בצליל קצר באוזניות או ברמקול של השיחה. כבוי: היא מקבלת "תפוס". שיחה שלישית תמיד מקבלת "תפוס".',
    "During a call, another call rings with a short tone in the call's headset or speaker. Off: it gets busy. A third call always gets busy.")
mac('Call_HoldAndAnswer', 'החזקה ומענה', 'Hold and answer')
mac('Call_EndAndAnswer', 'סיום ומענה', 'End and answer')
mac('Call_Switch', 'מעבר לשיחה', 'Switch to this call')
# Attended transfer (consult first, then REFER with Replaces)
for k, win in [('Call_Consult', 'Call_Consult.Content'), ('Call_CompleteTransfer', 'Call_CompleteTransfer.Content')]:
    mac(k, win=win)
mac('Call_TransferFailed', 'ההעברה נכשלה. השיחה עדיין אצלכם.', 'The transfer failed. The call is still with you.')
# A received transfer (REFER): the user chooses; nothing is dialed before
mac('Call_TransferRequest_Mac', win='Call_TransferRequest')
mac('Call_TransferAccept_Mac', win='Call_TransferAccept.Content')
mac('Call_TransferDecline_Mac', win='Call_TransferDecline.Content')
# DTMF mode per account (RFC 4733, SIP INFO or tones in the audio)
mac('AccountEditor_Dtmf', win='AccountEditor_Dtmf.Header')
mac('DtmfMode_Rfc4733', 'RFC 4733 (מומלץ)', 'RFC 4733 (recommended)')
mac('DtmfMode_SipInfo', 'SIP INFO', 'SIP INFO')
mac('DtmfMode_InBand', 'צלילים בתוך השמע (In-band)', 'Tones in the audio (in-band)')
mac('AccountEditor_DtmfHint_Mac', 'בחרו מצב אחר רק אם המרכזייה לא מזהה הקשות במצב הרגיל.',
    "Choose another mode only if the PBX does not detect key presses in the default mode.")
# Outgoing caller ID choice (P-Preferred-Identity)
for k, win in [('AccountEditor_CallerIds', 'AccountEditor_CallerIds.Header'),
               ('AccountEditor_CallerIds.PlaceholderText', 'AccountEditor_CallerIds.PlaceholderText'),
               ('AccountEditor_CallerIds.Description', 'AccountEditor_CallerIds.Description'),
               ('Dialer_CallerIdPicker', 'Dialer_CallerIdPicker.Header'), ('Dialer_CallerIdDefault', 'Dialer_CallerIdDefault')]:
    mac(k, win=win)
mac('AccountEditor_InvalidCallerId', 'אחד המספרים המזוהים אינו מספר טלפון תקין.', 'One of the caller IDs is not a valid phone number.')
mac('Contacts_ExportVcf', 'ייצוא כ-vCard', 'Export as vCard')
mac('Contacts_ExportCsv', 'ייצוא כ-CSV (אקסל)', 'Export as CSV (Excel)')
mac('Contacts_ImportFailed', 'לא ניתן לקרוא את הקובץ. בחרו קובץ vCard או CSV.', 'The file could not be read. Choose a vCard or CSV file.')
mac('Contacts_ImportNone', 'לא נמצאו בקובץ אנשי קשר חדשים.', 'No new contacts were found in the file.')
mac('Contacts_ImportFull', 'רשימת אנשי הקשר מלאה (עד {0}).', 'The contact list is full (up to {0}).')
mac('Common_SaveFailed', 'לא ניתן לשמור את הקובץ.', 'The file could not be saved.')
# Caller names from macOS Contacts (opt-in)
mac('Settings_MacContacts', 'שמות מאנשי הקשר של macOS', 'Names from macOS Contacts')
mac('Settings_MacContactsHint_Mac', 'מציג את שם המתקשר מאנשי הקשר של ה-Mac כשהמספר לא שמור באנשי הקשר של החייגן. אנשי הקשר נקראים רק במחשב הזה, ולא נשמרים ולא נשלחים לשום מקום.',
    "Shows the caller's name from the Mac's Contacts when the number is not saved in the dialer's contacts. Contacts are only read on this Mac; they are not saved or sent anywhere.")
mac('Settings_MacContactsCount_Mac', 'נקראו {0} אנשי קשר.', '{0} contacts read.')
mac('Settings_MacContactsDenied_Mac', 'לחייגן אין גישה לאנשי הקשר. אפשר לאשר אותה בהגדרות המערכת > פרטיות ואבטחה > אנשי קשר.',
    'The dialer has no access to Contacts. You can allow it in System Settings > Privacy & Security > Contacts.')
# "Also ring on the headset" (Settings > Audio)
mac('Settings_RingBoth', win='Settings_RingBoth.Header')
mac('Settings_RingBothHint_Mac', 'שיחה נכנסת מצלצלת גם ברמקול / באוזניות שנבחרו לשיחה, בעוצמה נמוכה יותר. רק כשנבחר התקן לשיחה והוא שונה מהתקן הצלצול.',
    'An incoming call also rings on the speaker / headset chosen for calls, more quietly. Only when a call device is chosen and it is not the ringing device.')
# Echo cancellation (Settings > Audio)
mac('Settings_EchoCancel', win='Settings_EchoCancel.Header')
mac('Settings_EchoCancelHint_Mac', 'מסיר את הקול של הצד השני שחוזר מהרמקולים אל המיקרופון, כדי שלא ישמע את עצמו. השינוי חל מהשיחה הבאה.',
    "Removes the other side's voice that comes back from your speakers into the microphone, so they do not hear themselves. The change applies from the next call.")
# Echo test and microphone level (Settings > Audio)
mac('Settings_MicLevel', win='Settings_MicLevel' + AN)
mac('Settings_TestEcho', win='Settings_TestEcho.Content')
mac('Settings_EchoTestHint_Mac', 'דברו, ותשמעו את עצמכם ברמקול של השיחות. הבדיקה נעצרת לבד אחרי 10 שניות, ולא זמינה בזמן שיחה.',
    'Speak and you will hear yourself on the call speaker. The test stops by itself after 10 seconds and is not available during a call.')
mac('Settings_EchoTestStop_Mac', 'עצירת הבדיקה', 'Stop the test')
mac('Settings_EchoTestFailed_Mac', 'לא ניתן לפתוח את המיקרופון או את הרמקול. בדקו שהם מחוברים ונסו שוב.',
    'The microphone or the speaker could not be opened. Check that they are connected and try again.')
mac('Settings_MicDenied_Mac', 'לחייגן אין גישה למיקרופון, והצד השני לא ישמע אתכם. אפשר לאשר אותה בהגדרות המערכת > פרטיות ואבטחה > מיקרופון.',
    'The dialer has no access to the microphone, so the other side will not hear you. You can allow it in System Settings > Privacy & Security > Microphone.')
# Conference (Merge, as Windows' CallManager.MergeAsync)
mac('Call_Merge', win='Call_Merge' + AN)
mac('Call_Merge_Mac', 'מיזוג', 'Merge')
mac('Call_Conference_Mac', 'שיחת ועידה', 'Conference call')
mac('Call_MergeFailed_Mac', 'לא ניתן למזג את השיחות.', 'The calls could not be merged.')
# Call recording (one WAV with both sides, as Windows; the files stay on the Mac)
mac('Call_Record', win='Call_RecordLabel.Text')
mac('Call_StopRecording_Mac', 'עצירת ההקלטה', 'Stop recording')
mac('Call_Recording_Mac', 'מקליט', 'Recording')
mac('Call_RecordFailed_Mac', 'לא ניתן להתחיל את ההקלטה.', 'The recording could not start.')
mac('Settings_Recordings_Mac', 'הקלטות שיחה', 'Call recordings')
mac('Settings_RecordingsHint_Mac', 'נשמרות רק במחשב הזה, בתיקייה של החייגן.', "Kept only on this Mac, in the dialer's folder.")
mac('Settings_ShowRecordings_Mac', 'הצגה ב-Finder', 'Show in Finder')
# About tab (Settings > About): the same entries as Windows' Settings > About, plus the GPL and source code line.
for k, win in [('Settings_About', 'Settings_About.Text'), ('Settings_AboutTitle', 'AppTitle.Text'),
               ('Settings_Licenses', 'Settings_Licenses.Header'), ('Settings_Website', 'Settings_Website.Header'),
               ('Settings_WebsiteHint', 'Settings_Website.Description')]:
    mac(k, win=win)
mac('Settings_Version_Mac', 'גרסה {0} ({1})', 'Version {0} ({1})')
mac('Settings_FreeSoftware_Mac', 'תוכנה חופשית בקוד פתוח, ברישיון GPL-3.0 ומעלה.', 'Free, open-source software under GPL-3.0-or-later.')
mac('Settings_SourceCode_Mac', 'קוד המקור', 'Source code')
mac('Settings_LicensesHint_Mac', 'זכויות היוצרים והרישיונות של הספריות שבתוכנה', 'Copyright notices and licences of the libraries in the app')
MAC_PLIST.append(('NSContactsUsageDescription', 'החייגן קורא את אנשי הקשר רק כדי להציג את שמות המתקשרים. הם לא נשמרים ולא נשלחים.',
                  "The dialer reads your contacts only to show callers' names. They are not saved or sent anywhere."))
MAC_PLIST.append(('NSMicrophoneUsageDescription', 'החייגן צריך את המיקרופון כדי שתוכלו לדבר בשיחות.',
                  'The dialer needs the microphone so you can talk in calls.'))
MAC_PLIST.append(('CFBundleDisplayName', 'חייגן אהבת ישראל', 'IVRTOP Dialer'))
MAC_PLIST.append(('CFBundleName', 'חייגן אהבת ישראל', 'IVRTOP Dialer'))


def write_xcstrings(entries, path):
    import json, re
    def fmt(s):
        return re.sub(r'\{(\d+)\}', lambda m: f'%{int(m.group(1)) + 1}$@', s)
    seen = {}
    for e in entries:
        seen[e[0]] = e
    strings = {}
    for key in sorted(seen):
        _, he, en = seen[key]
        strings[key] = {
            'extractionState': 'manual',
            'localizations': {
                'en': {'stringUnit': {'state': 'translated', 'value': fmt(en)}},
                'he': {'stringUnit': {'state': 'translated', 'value': fmt(he)}},
            },
        }
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w', encoding='utf-8', newline='\n') as f:
        json.dump({'sourceLanguage': 'he', 'strings': strings, 'version': '1.0'}, f, ensure_ascii=False, indent=2, sort_keys=True)
        f.write('\n')
    return len(seen)


def write(lang, idx):
    seen = {}
    for e in E:
        seen[e[0]] = e  # last definition wins (allows deliberate overrides)
    os.makedirs(os.path.join(ROOT, lang), exist_ok=True)
    out = ['<?xml version="1.0" encoding="utf-8"?>',
           '<!-- GENERATED by windows/scripts/generate-resw.py - edit the script, not this file. -->',
           '<root>',
           '  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>',
           '  <resheader name="version"><value>2.0</value></resheader>',
           '  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>',
           '  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>']
    for key in sorted(seen):
        out.append(f'  <data name="{escape(key, {chr(34): "&quot;"})}" xml:space="preserve"><value>{escape(seen[key][idx])}</value></data>')
    out.append('</root>')
    with open(os.path.join(ROOT, lang, 'Resources.resw'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(out) + '\n')
    return len(seen)


if __name__ == '__main__':
    n = write('he-IL', 1)
    write('en-US', 2)
    print(f'{n} strings written for he-IL and en-US')
    mac_res = os.path.join(os.path.dirname(__file__), '..', '..', 'mac', 'App', 'Resources')
    m = write_xcstrings(MAC, os.path.join(mac_res, 'Localizable.xcstrings'))
    write_xcstrings(MAC_PLIST, os.path.join(mac_res, 'InfoPlist.xcstrings'))
    print(f'{m} strings written for the macOS app (Localizable.xcstrings, InfoPlist.xcstrings)')
