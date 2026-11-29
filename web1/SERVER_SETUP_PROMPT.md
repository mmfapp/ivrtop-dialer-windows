צריך להוסיף לאתר הקיים `ivr.top`, בנתיב `/dialer/windows`, דף הגדרה סטטי לחייגן ה-Windows של אהבת ישראל.
הנתיב כבר מנותב בשרת.
**אין צורך בקוד צד שרת, במסד נתונים או ב-API.** מדובר רק בהגשת קבצים סטטיים ובכמה כותרות HTTP.

## הקבצים (מצורפים, תיקייה `dialer/windows/`)
| נתיב בשרת | קובץ |
|---|---|
| `https://ivr.top/dialer/windows` וגם `https://ivr.top/dialer/windows/` | `index.html` |
| `https://ivr.top/dialer/windows/setup.js` | `setup.js` |
| `https://ivr.top/dialer/windows/logo-on-white.png` | `logo-on-white.png` |

הלקוח יגיע עם קישור כמו `https://ivr.top/dialer/windows?user=101&pass=SECRET`.
הדף מעביר את הפרמטרים לאפליקציה (`ivrtop-dialer://setup?...`) בצד הלקוח בלבד.
**לשרת אסור לקרוא, לשמור, לעבד או לשלוח לשום מקום את `user` ואת `pass`.**

## דרישות
1. HTTPS בלבד: הפניה מ-HTTP ל-HTTPS ותעודה תקפה.
2. בנתיב `/dialer/windows` (כולל כל מה שמתחתיו):
   - **לכבות את רישום הגישה** (access log), או לפחות לא לרשום את ה-query string. הסיסמה עוברת בו.
   - כותרות על הדף עצמו: `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex, nofollow`.
   - בלי סקריפטים של אנליטיקה, פיקסלים, צ'אט, CDN חיצוני או שום הזרקה אחרת של האתר הראשי לתוך הדף.
     הדף צריך להיות מוגש כמו שהוא, בלי תבנית האתר.
   - אם מוסיפים כותרת CSP, להשתמש בדיוק בזו:
     `default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; script-src 'self'; base-uri 'none'; form-action 'none'`
3. `setup.js` מוגש עם `Content-Type: application/javascript`.
4. ליצור את התיקיות `https://ivr.top/dialer/windows/downloads/` ו-`https://ivr.top/dialer/windows/releases/stable/` (וגם `/beta/`).
   קובצי ההתקנה וקובצי העדכונים יגיעו בהמשך. אין להפעיל רשימת קבצים (directory listing).
   בתיקיית `releases` צריך `Cache-Control: no-cache`.
5. **לא לשנות שום דבר אחר:** לא את האתר הקיים, לא את רשומות ה-DNS, ולא את המרכזייה `sip.ivr.top`.

## דוגמת Nginx (להתאים לשרת הקיים)
```nginx
location = /dialer/windows { try_files /dialer/windows/index.html =404; access_log off;
  add_header Cache-Control "no-store" always; add_header Referrer-Policy "no-referrer" always; add_header X-Robots-Tag "noindex, nofollow" always; }
location /dialer/windows/ { access_log off; try_files $uri /dialer/windows/index.html =404;
  add_header Referrer-Policy "no-referrer" always; add_header X-Robots-Tag "noindex, nofollow" always; }
location /dialer/windows/downloads/ { autoindex off; }
location /dialer/windows/releases/  { autoindex off; add_header Cache-Control "no-cache" always; }
```

## בדיקות לאחר ההגדרה (לצרף את הפלט)
```bash
curl -sI "https://ivr.top/dialer/windows?user=test&pass=test"     # 200, text/html, no-store, no-referrer
curl -sI "https://ivr.top/dialer/windows/setup.js"                # 200, application/javascript
curl -sI "https://ivr.top/dialer/windows/logo-on-white.png"       # 200, image/png
curl -sI "http://ivr.top/dialer/windows"                          # 301 → https
```
בנוסף: לפתוח בדפדפן את `https://ivr.top/dialer/windows?user=test&pass=test`, לוודא שהדף מעוצב ושמופיעה השורה `test@sip.ivr.top`,
ולבדוק ב-access log שהסיסמה **לא** נרשמה.

## שלב מאוחר יותר (לא עכשיו)
קובץ `/.well-known/windows-app-web-link` יועלה לשורש הדומיין (`https://ivr.top/.well-known/windows-app-web-link`) רק אחרי שיהיה מזהה החבילה האמיתי של האפליקציה.
הוא יוגש בלי סיומת, עם `Content-Type: application/json` ובלי הפניות.
