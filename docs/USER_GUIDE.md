<p align="center"><img src="brand/neonsift-social.jpg" alt="NeonSift: find any photo, on your own machine" width="720"></p>

# Using NeonSift

NeonSift keeps a catalog of the photos on your computer and its drives, and finds them by
date or by describing what is in them. Everything happens on your own machine.

This guide is for someone who has installed NeonSift and wants to use it. Building it from
source is in the [README](../README.md).

## What stays on your machine

Your photos, and everything NeonSift makes from them. NeonSift never uploads a photo, a
thumbnail, a search or a statistic, and it has no account and no telemetry. The catalog, the
small copies it makes for browsing and the search data are files in a folder on your computer
(see [Where things are kept](#where-things-are-kept)).

Five things can cross a network, each only when you turn it on:

* **Access from other devices** lets a phone or another computer *on your own network*
  look through the library. It is off until you turn it on, and each device has to be
  paired with a code shown on your screen.
* **The search model** is downloaded once, when you ask for it (see [Search](#search-and-the-search-model)).
  It comes from Qualcomm's and Hugging Face's servers, which see your computer's internet
  address as any website does. No photo, search or catalog data is part of that.
* **Setting up the Snapdragon NPU** has Windows download Qualcomm's software for it from
  Microsoft, and then keep it up to date as it does its own parts (see [The Snapdragon NPU](#the-snapdragon-npu)).
  No photo, search or catalog data is part of that.
* **Looking for a newer version** of NeonSift itself (see [Newer versions](#newer-versions)).
  The Windows app asks once whether it may; until you say yes it asks nobody. With it on,
  at most once a day it asks GitHub, where NeonSift's releases are published, which
  version is the newest. Nothing about you or your photos is sent, and not the version
  you have either; GitHub sees your computer's internet address, as any website does.
  Nothing is downloaded or installed.
* **The map** (from version 0.3) shows your photos where they were taken. Its pictures come from
  OpenStreetMap's server, or one you choose, and are fetched as you look around. The server
  sees your computer's internet address, the name NeonSift with a link to its project page,
  and which parts of the map are asked for. From that it can tell roughly where you look, and
  close up which street; going to where a photo was taken asks for the map around that place.
  Your photos, their exact positions and their number are never sent. The map is off until you
  turn it on at the computer itself, and NeonSift says all this before you do. What paired
  devices look at is asked for by your computer, so they ask nobody else. The pictures are
  kept on your computer for a while, to be shown again without asking; with the map
  turned off nothing more is asked for, and they are deleted. If one of them cannot be deleted at that moment, because
  another program holds it open, say, NeonSift tries again the next time it starts.

NeonSift is built on two pieces of Microsoft's software that it carries with it, the
Windows App SDK and the Windows ML runtime. They are under Microsoft's license terms, and
those terms let the software send Microsoft information about the computer and how the
software is used. NeonSift does not ask them to send anything and gives them no photos.

## What you need

* Windows 11 on an ARM64 (Snapdragon) or x64 computer.
* For search on a Snapdragon X computer, the built-in NPU can be used once you have set it
  up (see [The Snapdragon NPU](#the-snapdragon-npu)); it needs Windows 11 version 24H2 or
  later. Without it, and on other computers, the processor does the work, which is slower
  but finds the same photos.
* For the phone app, Android 8 or later on the same Wi-Fi network as the computer.

## Install

Download the installer for your computer from the [release page](https://github.com/mikelor/NeonSift/releases/latest): `NeonSift-<version>-arm64.msi`
for a Snapdragon computer, `NeonSift-<version>-x64.msi` for an Intel or AMD one. Open it.
It installs for you alone and does not ask for an administrator.

Windows may say the file is from an unknown publisher. NeonSift's installers are not
signed with a paid certificate yet; choose **More info**, then **Run anyway**, if you
trust where you got the file.

Start NeonSift from the Start menu. To remove it, use **Settings > Apps > Installed apps**.
Removing the app leaves your catalog where it is; see [Removing everything](#removing-everything).

If you have NeonSift 0.1, close it and open the new installer: it takes the old version's
place. Your catalog, the small copies, the search model, the NPU setup, the paired devices
and the Start menu entry stay as they are. NeonSift 0.2 is a new Windows app that draws its
own screens; the first time it starts it removes one folder the old app's built-in browser
left behind (`webview`, in the data folder), which held nothing of yours.

## Add your photo folders

Open **Settings**, then **Folders**, and under **Add a folder** choose **Choose a folder…**. Pick a folder of photos: on the internal
disk, an external drive or a network share. NeonSift starts looking through it at once,
and you can add more while it works.

NeonSift only reads your folders. It never moves, renames, changes or deletes a photo, and
it writes nothing into them.

What happens to each photo, in order:

1. **Found and fingerprinted.** The file is noted with a fingerprint of its contents, so
   a copy or a moved file is recognized and not treated as new.
2. **Made browsable.** Its date, camera and size are read and two small copies are made:
   one for the grid and one for looking at it large. The photo now appears under **Photos**.
3. **Made searchable.** The search model looks at the photo once. After this it can be
   found by describing it.

While NeonSift is open it keeps your folders up to date by itself. A photo you copy into
one of them, on a disk that is built into the computer, appears a few seconds later; one you
delete or move is marked the same way. Folders on a drive that can be unplugged (a USB disk,
a memory card) and on a network share are not watched: keeping watch on such a drive would
stop Windows from ejecting it, and a share does not always say what changed. Every folder
that is connected is looked through again every 15 minutes, which is when changes on those
drives show. **Scan for changes**, under **Settings**, **Folders**, looks through
everything now.

One thing follows from keeping watch. While NeonSift is open, Windows will not rename or
move a folder that one of your watched folders on a built-in disk is inside: with
`D:\Photos\2024` added, renaming `D:\Photos` says the folder is in use. The watched folder
itself, and everything in it, can be renamed and moved as always. To rename the folder
above, turn off **Keep folders up to date** under **Settings**, **Folders**, and turn it on
again afterwards; or close NeonSift, or add that folder instead. While it is off, NeonSift
still looks through your folders when it starts, when a drive returns, every 15 minutes (unless set otherwise) and
when you choose **Scan for changes**. A paired device does not have this switch.

The strip along the bottom of the window says what is going on and how many photos are
left. You can browse and search while it works. On battery NeonSift slows the third step
down so it does not drain the machine; plugged in, it runs at full speed.

Formats: JPEG, PNG, TIFF and WebP always; HEIF and AVIF when Windows has the codec for
them (free in the Microsoft Store as "HEIF Image Extensions" and "AV1 Video Extension");
camera RAW files through the preview picture the camera stored in them. A file that cannot
be read is listed with the reason and does not stop the rest.

**A RAW file and its JPEG are one photo.** When a camera saved both, with the same name in
the same folder (`IMG_0001.JPG` and `IMG_0001.CR2`), NeonSift lists the photo once and shows
the JPEG. Counts, searches, albums and tags treat the two files as one photo, and a filter
on a RAW kind of file finds it. A HEIC takes the JPEG's place when there is no JPEG. If the
JPEG is deleted, the RAW is the photo from the next scan on, still in its albums and under
its tags. Files in two different folders are two photos, and so is a picture you exported
as PNG or TIFF. Both files are untouched on your disk.

Such a photo says **RAW+JPEG** in the corner of its picture, or **RAW+HEIF** when a HEIC
is the file shown. Open it and its details list both files, each with its kind and size. In
the Windows app each file has its own **Show in Explorer**; **Open** and **Copy** are of
the file that is shown, the JPEG or the HEIC. Adding the photo to an album or tagging it
covers both files.

If you move one of the two files to another folder and leave the other, they are two
photos from the next scan on, and an album or tag the photo had then lists both. Take out
the one you do not want there.

## Browse

**Photos** shows everything, newest first, grouped by month. Scroll, or select a photo to
see it large with what is known about it: when it was taken, the camera and lens, its
size, and which folder and drive it is on. The arrow keys step through photos and Escape
closes the photo.

In the Windows app:

* The folders you added are listed down the left, under **All photos**. Choose one to see
  only its photos, and open it to reach the folders inside.
* An open photo can be made larger: the plus and minus keys, 0 for the whole photo again, or
  a double-click.
* **Show in Explorer** opens the photo's folder with the file selected, **Open** opens the
  original in its own program, and **Copy** copies the file, to paste in Explorer or
  another program. A photo, or several selected ones, can also be dragged to Explorer or
  another program, which copies the files. NeonSift itself never changes the file.
* To select photos, point at one and press the round tick in its corner. Ctrl with a click
  does the same; Shift with a click selects from the photo you ticked last to this one; and
  Ctrl+A selects all of them. With the keyboard, Space selects the photo you are on and Shift
  with an arrow key selects as you move. By touch, press and hold a photo and choose
  **Select**; then tick others, or press and hold another and choose **Select to here**.
  How many are selected stays above the photos with what you can do with them, and
  **Select none** (or Escape) lets them go. The right mouse button has the same commands.
* What you selected stays selected while you scroll, and while NeonSift finds more photos
  or reads their dates and moves them: it is the photos that are selected, not their places.
  After **Select all**, photos that arrive later are selected too. Choosing another folder,
  search or filter starts with nothing selected. A selected photo whose file has since been
  removed from the library is still counted until you select again; a copy leaves it out and
  says how many photos it could not reach.

### Show only some of them

You can narrow what you see by the days photos were taken, the drive and the folder they are
in, the camera, the kind of file and your tags. This works with or without a search, and before you have
the search model.

In the Windows app the filters are a toolbar under the search box, always there: **Taken**,
**Drive**, **Folder**, **Camera**, **File type** and **Tag**. Select one to choose from its list;
**Folder** takes you to the folders down the left. A filter in use says what it is set to,
and the **X** after it takes it off. In a narrow window the filters that do not fit are under
the **...** button at the end of the toolbar, and a filter in use is the last to go there. With
the keyboard, Tab reaches the toolbar and the left and right arrow keys move between its
filters. Escape in the search box clears the words you typed and keeps your filters.

On a phone or in a browser, **Filters**, beside the search box, opens the same choices, with
the drives offered when you have more than one.

You can tick several drives, cameras, file types or tags. Two cameras show the photos from either
one; a camera and a file type show only the photos that match both. Choosing a second drive
takes the folder away, because a folder is on one drive.

On a phone or in a browser, folders open one level at a time: choose one, and the folders
inside it join the list; in the Windows app the folders are the list down the left. While
you choose by date, photos with no date recorded are left out.

On a phone or in a browser each filter in use is shown under the box; select it to take it
away. **Show all photos**
(**Clear** on a phone) removes the filters and the search together. The box and the filters
stay at the top as you scroll.

### Files you have more than once

In the Windows app, **Identical files**, at the end of the filters' toolbar, lists the files
that hold the same thing: a photo you copied to a second folder, or the same card imported
twice. The files are in groups, the ones that take the most extra space first. Each
file shows its folder and drive and when it was last changed, and **Show in Explorer** opens
its folder with the file selected.

NeonSift never deletes or moves a file. What to keep is yours to decide, in Explorer.

Two files are listed as identical when they are the same size and a fingerprint NeonSift
takes of each file's whole contents is the same. NeonSift does not compare the files byte by
byte. Two different files of the same size sharing a fingerprint by chance is not something to
expect, but if a file matters and you are about to delete its copy, open both first. The
fingerprint is taken again when a file's size or its date changed, so a file altered by
something that kept both is listed by what it held before.

A resized or re-saved copy of a picture is a different file, and so is a RAW file beside its
JPEG; neither is listed. A file on a drive that is not connected is still
listed, and says so; connect the drive to see it in Explorer. While NeonSift is still reading
your photos the list is not complete, and the screen says so. If the identical files change
while the list is open, **Show more groups** adds nothing and the screen offers **Show the
list again**, so that no group is shown twice or left out.

## The map

*From version 0.3.* **Map**, in the title bar, shows your photos where they were taken, if the
camera or phone wrote that down. Phones do unless you turned it off; most cameras do not.

![A map of the world with a small photo at each of seven places, and how many photos were taken there](images/map-world.jpg)

[Watch the tour](images/map-tour.webp), a moving picture of half a minute: a group of 99 photos opens as a strip under the map (since version 0.3.1 you come to it from the stack), zooming in twice
takes it apart into places in the Alps, a photo chosen in the strip is ringed on the map, and a
group of 13 opens as a web around its place.

*The Windows app. Generated pictures, not anyone's photos. Map © [OpenStreetMap](https://www.openstreetmap.org/copyright) contributors.*

### Turning it on

The first time you open the map it asks **Show your photos on a map?** and says what the map's
server gets to see, which is also under [What stays on your machine](#what-stays-on-your-machine).
**Turn on the map** fetches the pictures of the map from then on. With **Not now** nothing is
fetched, and your photos are in their places on an empty background; everything below works
there too.

You can change your mind with **Turn on the map's pictures** and **Turn off the map's pictures**,
which are under **Map options** in the Windows app and above the map in a browser on the computer itself. Turning them off ends all requests at once and deletes the
ones kept on your computer; one that cannot be deleted just then is deleted the next time NeonSift starts. The map is turned on and
off at the computer itself, for your paired devices too.

### Looking around

Drag the map to move it. The mouse's wheel, a double-click or the **+** and **−** buttons zoom.
On a touchpad two fingers move the map and a pinch zooms; by touch, one finger moves it and a
pinch zooms. With the keyboard the arrow keys move the map, plus and minus zoom, and Tab goes
to the photos on it.

One photo in a place is shown as itself; choose it to open it. Photos close together are a
group: one of them, with how many there are. Zoom in and a group comes apart into smaller ones.
Choose a group to see its photos:

* **They open as a web**, around their place on the map: up to 22 of them, and fewer in a small window or on
  a phone. Choose one to open it. Choose the map beside them, or press Escape, to close the web.

  ![Thirteen photos spread out around their place on the map, joined to it by lines](images/map-web.jpg)

* **When there are more, the last one is a stack** that says how many, such as **+16**. Choose it to see all
  the photos of the group in a strip under the map. Choose a photo in the strip and a ring on the map
  shows where it was taken; choose it again to open it. **Zoom in on these** takes the map to
  where the group's photos are. **Close**, or Escape, puts the strip away.

  ![A strip of 36 photos under the map. One is chosen, and a ring on the map shows where it was taken](images/map-strip.jpg)

The line above the map says how many photos are on it, and how many more have no position. Those
are only in **Photos**.

### Searching on the map

The search box and the filters work on the map as they do in Photos. A search puts at most 120
photos on the map, the closest ones, as it does in Photos.

In the Windows app it is one search: go from Photos to the map or back and it goes with you. On a phone or in a
browser each of the two has its own, and choosing the other in the menu starts without one. In the Windows app the folders are chosen in Photos, and the map then shows that folder.

### Only in the Windows app

* **Photos near here**, beside an open photo that has a position, goes to the map around the place
  it was taken. A ring marks the place, and all your photos around it are shown, not only those
  you had searched for. Go back to Photos and the photo is still open.
* **Photos in view** keeps a strip under the map with every photo in the part you are looking at, and
  the strip follows as you move. It stays on, also the next time you start NeonSift, until you turn it off.
* **Show in a grid** shows an open group, or the photos in view, as the grid you know from Photos, where
  you can select them, add them to an album and tag them. **Back to the map** returns to where you
  were.

### When the map has gaps

If the map's server does not answer, or you are offline, the map says so. Parts you looked at
before are shown from your computer where it still has them, and your photos stay in their places. NeonSift tries again
by itself. It keeps at most 500 MB of the map's pictures and lets go of the ones you looked at longest ago.

OpenStreetMap is run by volunteers, for everybody, and may turn a program away. For that case, or if you run
a map server of your own, **Map options**, **Choose another map server** takes another address in the
Windows app. The map is turned off when you change it, and you are asked again about the
new server.

## Albums

An album keeps photos together under a name: a trip, a person, the ones to print. A photo can
be in several albums. Putting a photo in an album does not move or copy its file, and taking
it out, or deleting the album, does not delete it.

In the Windows app:

* **To make an album from photos**, select them in **Photos** (after a search, too) and
  choose **Add to album** above the photos. Pick an album you have, or type a name for a new
  one, and choose **Add**. NeonSift says how many were added and how many were in the album
  already. The right mouse button on a photo, and **Add to album** beside an open photo, do
  the same for that one photo. After **Select all**, all of the photos listed are added,
  including the ones you have not scrolled to.
* **Albums**, at the top of the window, shows your albums by name, each with its newest
  photo and how many it holds. **New album** makes an empty one. Select an album to open it.
* **An open album** is the same grid as Photos: you can search in it, filter it by date,
  drive, folder, camera, file type and tag, open a photo and select photos. The arrow at its top left goes back to the albums. To take photos
  out, select them and choose **Take out**; they stay in your library.
* **To rename or delete an album**, use **Album** above its photos, or the right mouse
  button on it in the list (F2 and Delete with the keyboard). Deleting asks first and says
  that the photos stay. Two albums cannot have the same name, whatever the capitals.

A photo whose file NeonSift cannot find any more is kept in its albums and is not shown or
counted; it is back when the file is. Albums are kept in NeonSift's data folder, not in your
photo folders.

On a phone or in a browser, **Albums** lists your albums and opens them to look through.
Albums are made and changed in the Windows app only.

## Tags

A tag is a word of your own on a photo: a person, a place, *to print*. A photo can have
several. Tags are kept in NeonSift's data folder; nothing is written into a photo's file, and
removing a tag never removes a photo.

In the Windows app:

* **To tag photos**, select them in **Photos** and choose **Tags** above the photos, or
  open one photo and choose **Tags** beside it. The right mouse button on a photo has
  **Tags…** too. You see the tags those photos already have, and for several photos, how
  many of them each tag is on. Type a tag under **Add a tag** and choose **Add**; as you
  type, the tags you already use are offered. **Take off** beside a tag takes it off those
  photos. Each change is made at once. Choose **Done** when you have finished.
* **To see the photos with a tag**, choose **Tag** in the toolbar of filters and tick it.
  Tick several to see photos with any of them. It works with the other filters, in an
  album, and with a search.
* **To rename a tag, or remove it from every photo**, choose **Tag** in the toolbar and
  then **Rename or remove tags…**. Removing asks once more and says how many photos have
  the tag; the photos stay. A tag is also gone when you take it off the last photo that
  had it. A tag that is only on photos whose files are missing stays in the list with no
  photos, and counts them again when the files are back. Two tags cannot have the same
  name, whatever the capitals.
* An open photo lists its tags with its other details.

On a phone or in a browser an open photo shows its tags, and **Tag** is among the filters.
Tags are added and removed in the Windows app only.

## Keeping your albums and tags safe

Your albums and tags are the one thing in NeonSift's data folder that NeonSift cannot make
again from your photos. Everything else there, it builds again by reading the folders you
added. So export them to a file now and then, and keep the file where you keep your other
backups.

In the Windows app, open **Albums** and choose **Export or read in** above the albums:

* **Export albums and tags…** asks where to save and writes one file there, named
  `NeonSift albums and tags` with the day's date, ending in `.json`. NeonSift suggests no
  photo folder. If you pick a place inside a folder NeonSift watches, it asks before it
  saves there; the file is not a photo and does not show up in the library. Nothing but
  that file is written, and your photos are not read or changed.
* **Read albums and tags from a file…** asks for such a file and puts back what it holds.
  Albums and tags are told by name, whatever the capitals: one you still have keeps
  everything it has and gets back what it lacks, one you do not have is made. Nothing is
  renamed, emptied or removed, so reading the same file twice changes nothing more.

It works in the library the file came from, and in a new one: after `catalog.db` was
deleted, on a new installation, or on another computer that has the same photos. Add your
photo folders in **Settings**, **Folders**, as you had them, and then read the file in. The
folders come first: a library that has no folder on a drive yet cannot keep a place for
the photos on it, and says which photos it left out. A folder you add later is no trouble:
read the file in once more after it.

NeonSift finds each photo by where it was, and by its content when it has been moved or
renamed since. When it has finished, it says what it did, and names:

* **Photos that are not in the library now.** Their places in albums and under tags are
  kept, and they come back by themselves when their folder is added or their drive is
  connected and NeonSift has read the files. Until then they are not shown or counted.
* **Photos that were left out.** They were on a drive this library has no folder on yet,
  and no photo here holds the same picture. Add the folder, then read the file in again.

The file is plain text that other programs can read: the drives by name, each photo by its
drive, its path on that drive and a fingerprint of its content, then each album and each
tag with its photos. It holds no pictures. It does hold the names of your folders and
files, so keep it as you would keep a list of them.

One file holds up to 200,000 photos in albums and under tags, 10,000 albums and 10,000
tags. With more than that, NeonSift says so and saves nothing, where it would otherwise
write a file it could not read back.

This is done at the computer NeonSift runs on. A phone or a browser on another device can
neither export nor read in.

## Search and the search model

Type what you are looking for in the box above the grid: *dog on a beach*, *red car at
night*, *birthday cake*. NeonSift shows the photos that match best, best first. The
filters you have chosen apply to a search too.

The same box finds photos by name. Type part of a file's name, a folder's, a camera's or a
lens's, a tag or an album's name: *IMG_4012*, *Lisbon*, *GH5*. A word needs three characters
or more to be looked for in names, capitals do not matter, and neither do accents. A
shorter word, such as a two-character name in Chinese or Japanese, is not found this way;
for a tag that short, choose it with the **Tag** filter. When what
you typed is exactly the name of a tag or an album, or of a file, those photos come first,
newest first. The other photos found by name are mixed in with the ones found by what is in
the picture. A photo found by name has **By name** on it, and the line above the photos says
how many there were. Names are found without the search model; the line then says that
what is in the pictures was not searched.

A search looks through the photos that are searchable when you make it. If NeonSift is still
working through your photos, the line above the results says **More photos can be searched
now** once there are enough new ones, and **Search again** includes them. On a phone or in a
narrow browser window only the button appears, near the bottom of the screen. What you are looking at does
not change until you choose it.

From an open photo, **Find similar photos** searches by the picture itself.

**Back** returns to your last search or filters, and closes a photo if one is open;
**Forward** goes the other way (Alt with the left and right arrow keys). In a
browser you can bookmark a search. That also means a browser keeps your searches in its
history, like any page you visit; NeonSift itself keeps no record of them, and a private window
leaves none.

Searching by what is in a picture needs a model: a 1.4 GB set of files that is not part of NeonSift. Until it is
there, everything else works, names included, and **Engine**, under **Settings**, says "the model is not installed" and which
file is missing.

### Getting the model

The first time you open NeonSift, a line above your photos says that search needs its
model. **Get it** takes you to **Engine**; **Not now** puts the line away, and **Engine**
still offers the model whenever you want it.

Under **Search model**, **Engine** says what you would be getting before anything happens:

* The model is SigLIP 2, made by Google and published under the Apache License 2.0.
  Downloading it means using it under that license, which lets anyone use it for anything.
* NeonSift uses the copy that Qualcomm AI Hub converted to run on PCs. Qualcomm AI Hub
  lists it under the same license and states no separate terms for its copy.
* Your computer fetches it from Qualcomm's storage at Amazon, and one small file from
  Hugging Face, which hands it over from its own content network. Those servers see your
  computer's internet address, as any website does. Nothing about your photos is sent.

**Download the search model** starts it. A bar shows how far it is, and you can keep using
NeonSift meanwhile. NeonSift checks every file it downloads against a fingerprint it carries, and puts none
in place that does not match. When the files are in place NeonSift
restarts its engine, which takes a few seconds, and starts making your photos searchable.
(In a browser, where NeonSift cannot restart the engine, it asks you to close NeonSift and
open it again.)

**Stop the download** stops it and keeps what has arrived; asking again later carries on
from there, and so does a download that broke off because the connection did. It needs
about 3 GB free while it downloads and unpacks, and 1.5 GB afterwards. What a stopped
download keeps can be as much as 1.4 GB: if you do not mean to carry on, delete the
`.download` folder inside `models` (see [Where things are kept](#where-things-are-kept))
to have the space back.

Only the person at the computer NeonSift runs on can do this. A paired phone cannot.

### Adding the model by hand

You can also put the files there yourself, which needs a command line:

1. Get the two halves of the SigLIP2 base (patch 16, 224) model from Qualcomm AI Hub.
   This needs Python: `pip install qai-hub-models`, then
   `qai-hub-models fetch siglip2 -r onnx -p float`. It is published under the Apache 2.0
   license.
2. Get `tokenizer.model` from `google/siglip2-base-patch16-224` on Hugging Face.
3. Put the files in the `models` folder inside NeonSift's data folder
   (`%LOCALAPPDATA%\NeonSift\models`), laid out like this:

   ```
   models\siglip2-float\siglip2-onnx-float\image_encoder_onnx\image_encoder.onnx  (and image_encoder.data)
   models\siglip2-float\siglip2-onnx-float\text_encoder_onnx\text_encoder.onnx    (and text_encoder.data)
   models\siglip2-tokenizer\tokenizer.model
   ```
4. Restart NeonSift. **Engine** now names the model, and the strip at the bottom counts
   photos as they become searchable.

## The Snapdragon NPU

On a Snapdragon computer, photos can be made searchable on the NPU, which is quicker than
the processor. The software that drives the NPU belongs to Qualcomm. It is not open
source, it is not part of NeonSift, and it comes under Qualcomm's license.

The first time you open NeonSift on a Snapdragon computer, a line above your photos says
so and offers to set the NPU up. **Set it up** takes you to **Engine**; **Not now** puts
the line away for good, and the offer stays on the **Engine** screen for whenever you want
it. Nothing is downloaded from that line.

On **Engine**, under **Snapdragon NPU**, it says what will happen. Qualcomm does not publish its license on a page of its own: the text is the
LICENSE.pdf inside the download of Qualcomm's Neural Processing SDK, and the screen links
to that and to Microsoft's notice that says so. Setting the NPU up means you agree to use
Qualcomm's software under that license. If you choose **Set up the NPU**:

1. NeonSift notes that you agreed, when, and what the screen told you, in its own folder.
2. It asks Windows to install Qualcomm's software. Windows downloads it from Microsoft,
   keeps one copy for every app on the computer, and updates it. If it is already there,
   nothing is downloaded.
3. NeonSift starts its engine again by itself, which takes a few seconds, and **Engine**
   then shows "Snapdragon NPU" as the inference backend. (If you are using NeonSift in a
   browser on the computer and not the app, close NeonSift and open it again instead.)

If you leave it alone, NeonSift uses the processor and asks Windows for nothing. You can
change your mind on the same screen with **Stop using the NPU**: the app starts its engine
again and carries on with the processor. Windows keeps Qualcomm's software, because other apps may be using it.

This can only be done at the computer itself, not from a paired phone or browser.

## Drives that come and go

Photos on an external drive or a network share stay in the catalog when the drive is not
connected. You can still browse and search them, with their small copies; they are marked
as not connected, and the photo's details say which drive holds the original. When the
drive is connected again NeonSift notices and checks it for changes.

A photo whose file has gone from a connected drive is marked as missing. It is not removed
from the catalog by itself.

## The phone app and other devices

You can look through the library from an Android phone on the same Wi-Fi network.

The installed Windows app answers the **NeonSift app for Android**. Get it from the
[release page](https://github.com/mikelor/NeonSift/releases/latest): on the phone, download
the file whose name ends in `.apk` and open it. It is in no store, so Android asks once
whether files from your browser may be installed; say yes for this one. A later version is
installed the same way, over the one you have. (A copy built from the source is signed
with another key: uninstall it first, and pair again.) The steps below are for the app. A
**browser** on a phone, a tablet or another computer can look through the
library too, but only when NeonSift is run from the source with its web host (the README
says how); the installed app does not serve browsers. Where this guide says "in a
browser", it means that.

1. On the computer, open **Settings**, then **Devices**, and turn on **access from other devices**. NeonSift
   restarts its engine, which takes a few seconds. If Windows asks whether to allow
   NeonSift on your network, allow it for private networks. **Devices** then says whether
   Windows Firewall lets a phone through on the network the computer is on; see below if it
   does not.
2. Choose **Show a pairing code**. A square code appears.
3. On the phone, open the camera, point it at the square and open the link it offers. The
   NeonSift app opens and asks whether to pair with that computer. Choose **Pair**.
   On Android 17 the phone first asks whether NeonSift may reach devices on your network;
   say yes, since that is how it reaches your computer.

A code works once and for five minutes. If the camera will not read it, the phone app also
lets you type the address, port and code shown on the computer; it then shows the
computer's certificate fingerprint for you to compare with the one on **Devices** before
it pairs.

The phone app says, over your photos, when it and NeonSift on the computer are different
versions. If the app is the older one it says **A newer version of this app goes with your
computer**, and **How to get it** opens this guide in the phone's browser; the app is
on the release page, and it downloads and installs nothing itself. If the computer is the older one it says so, and the thing to do is to
update NeonSift on the computer; **Filters** on the phone says the same when it cannot
filter for that reason. **Not this version** puts the line away until the computer's
version or the app's changes.

The app asks nothing of the internet for this: it compares its own version with the one
your computer gives it. To stop it saying anything, open **Settings**, then **About** on
the phone, and turn off **Say when this app and the computer are different versions**.

A paired device can browse, search and look at [the map](#the-map). It cannot add or remove folders, and it never
receives your original files, only the small copies.

To stop a device, open **Settings**, then **Devices** on the computer and remove it. It loses access at once.
To stop all access, turn **access from other devices** off: nothing outside the computer
can reach NeonSift then. On the phone, **Settings > Engine > Forget this computer** removes what the
phone keeps about the computer.

If the phone says **Your computer is not answering**, NeonSift is not running on the
computer, access from other devices is off, the phone is on another network, or Windows
Firewall is in the way. The phone keeps trying and comes back by itself.

### When Windows Firewall is in the way

Windows asks about NeonSift once, the first time it listens for other devices. If the
question was closed, or answered for another kind of network than the one the computer is
on now, a phone gets no answer and nothing on the phone says why. While access from other
devices is on, **Devices** on the computer looks at Windows Firewall and says so:
**Windows Firewall is in the way**, with the kind of network (Private or Public) it is
shut on.

Choose **Allow through Windows Firewall**. Windows asks for an administrator's permission,
and NeonSift then adds one rule, named *NeonSift (access from other devices)*: its engine
may answer devices on the same local network, on the one port **Devices** shows, on
Private networks (and a domain's, at work). It lets no other program through, and it
removes and changes no rule. If you answer No, nothing is changed.

* NeonSift never opens a **Public** network, which is what Windows calls one it was not
  told to trust, such as a café's. If the network is your own, tell Windows it is Private
  (**Settings > Network & internet**, then the network's properties) and open **Devices**
  again.
* If **Devices** offers no button, it says why. Windows may be set to block all incoming
  connections (**Windows Security > Firewall & network protection**). A rule may block
  NeonSift: Windows adds one when its question about a program is closed or answered No,
  **Devices** names it, and NeonSift removes no rules, so delete it yourself in **Windows
  Defender Firewall with Advanced Security**, under **Inbound Rules**, then open
  **Devices** again. Or the computer is looked after by someone whose settings ignore rules
  made on it; they can allow NeonSift's engine.
* If **Devices** says Windows Firewall is not stopping paired devices and the phone still
  gets no answer, look at a VPN or another security program on the computer: NeonSift
  cannot see those.

The rule stays when access from other devices is turned off, and when NeonSift is
uninstalled or moved, since removing it would need an administrator. With access off
NeonSift does not listen on the network, so the rule lets nothing in. It names the engine
by where it is installed, a folder your own account can write to: a program run as you
that put itself in the engine's place would get the same allowance (that port, from the
local network). To take the rule away, delete it in **Windows Defender Firewall with
Advanced Security**, under **Inbound Rules**.

## About NeonSift

**About**, under **Settings**, says which version you have and links to the
source code, this guide and the place to report a problem. It names NeonSift's own license
(MIT) and the license of its artwork, which is separate: Creative Commons
Attribution-NonCommercial 4.0, with a link to that license's page. Those four links open in
your browser. Nothing else on the screen uses the network but **Look for a newer
version**, and that only while you have it turned on.

### Newer versions

The first time the Windows app opens it asks, over your photos, **May NeonSift look for a
newer version of itself?** It says what looking sends. Nothing is asked of the internet
until you answer, and the question is not put again: **Yes, look** turns looking on, **Not
now** leaves it off.

The switch is under **Settings**, **About**, as **Look for a newer version**, and can be
changed at any time. With it on:

* NeonSift looks when it starts, at most once a day. **Look now** looks when you ask, and
  always says what it found.
* When there is a newer version, a line over your photos says which. **See what is new**
  opens that release's page in your browser, where the installer is. NeonSift downloads
  and installs nothing itself: you install the newer version over the old one, as before.
* **Not this version** stops NeonSift from mentioning that version by itself. **Look now**
  still says it, and the next version after it is mentioned again.
* If it cannot look, for want of a connection or because GitHub refused, nothing is said
  unless you pressed **Look now**; the reason is in the app's log.

With the switch off nothing is asked of GitHub, and **Look now** is not there.

The phone app does not ask GitHub at all. It learns from your computer which version goes
with it; see [The phone app and other devices](#the-phone-app-and-other-devices).

### What NeonSift is built from

**About** also lists every piece of software NeonSift is built from, with who published it and
under what license. Choose one to read its license there; **Find a package** narrows the
list. The texts are inside NeonSift, so they can be read with no connection. The search
model and the Snapdragon NPU's software are listed apart, because they are not part of
NeonSift: on the computer NeonSift runs on, the screen says whether each is there, and the
date you agreed to Qualcomm's license if you did. The same screen is there on a paired
phone and in a browser.

## Where things are kept

Everything NeonSift makes is in one folder, `%LOCALAPPDATA%\NeonSift` (paste that into
Explorer's address bar):

| In it | What it is |
|---|---|
| `catalog.db` | The catalog: what was found, where, and what is known about each photo, and your albums and tags |
| `thumbs` | The small copies used for browsing |
| `models` | The search model, once it is downloaded or you have put it there |
| `model-declined.txt` | That you said "not now" to the search model, so NeonSift does not bring it up again by itself |
| `npu-cache` | The model prepared for the Snapdragon NPU; made again if deleted |
| `npu-declined.txt` | That you said "not now" to the NPU, or stopped using it, so NeonSift does not bring it up again by itself |
| `npu-licence-accepted.txt` | When you set the NPU up and agreed to Qualcomm's license for it; deleting it is the same as **Stop using the NPU** |
| `logs` | What the engine and the app reported, for when something goes wrong |
| `app-settings.json` | Whether access from other devices is on |
| `folder-watching-off.txt` | That you turned **Keep folders up to date** off |
| `map-turned-on.txt` | That the map was turned on, when, and for which server; without it the map is off |
| `map-turned-off.txt` | That the map was turned off, when the file above could not be deleted |
| `map-server.txt` | The map server you chose in place of OpenStreetMap's, if you did. Its address may hold a key of yours: leave this file out when you share the folder |
| `map-tiles` | The map's pictures, which show where on the map you looked; deleted when you turn the map off, or at the next start if that could not be done |
| `map-strip-follows.txt` | That **Photos in view** is on, under the map |
| `update-check.json` | Whether NeonSift may look for a newer version, when it last looked, and a version you said "not this version" to |
| `lan-certificate.pfx` | The certificate other devices recognize your computer by |

As a guide to size: 100,000 photos need about 7 GB here, most of it the small copies,
plus the model.

**What to back up.** Your photos, which are not in this folder and which NeonSift never
changes; and the file from **Export albums and tags…** (see [Keeping your albums and tags
safe](#keeping-your-albums-and-tags-safe)). The rest of this folder can be made again: the catalog and the small copies by
adding your folders, which takes as long as it did the first time, and the model by
downloading it. Paired devices have to be paired again. Backing up the whole folder while
NeonSift is closed keeps all of it, and is the quicker way back when you have room for it.

## Removing everything

Uninstalling NeonSift removes the app and leaves the data folder, so installing again
finds your catalog as it was. To remove everything, uninstall and then delete
`%LOCALAPPDATA%\NeonSift`. Your photos are never touched by either.

## When something is wrong

* **Search finds nothing, or the box says photos are not searchable yet:** open **Settings**, then **Engine**.
  It says whether the model is installed and how many photos are still to be made
  searchable.
* **The NPU is set up but Engine shows the CPU:** **Engine** says why beside the backend.
  If Windows no longer has Qualcomm's software, **Set up again** asks for it once more.
* **A photo is not on the map:** its details show a **Location** if the camera or phone recorded
  one. NeonSift does not guess where a photo was taken.
* **The map is empty behind the photos:** its pictures are off (**Map options** turns them on), or the
  map's server is not answering, which the line over the map says.
* **A folder shows fewer photos than it holds:** files NeonSift could not read are listed
  with the reason; a format may need a codec from the Microsoft Store.
* **The app says the engine is not answering:** it restarts its engine by itself. If it
  keeps happening, the newest file in `%LOCALAPPDATA%\NeonSift\logs` says why.
* **The phone will not pair:** check that both are on the same network, that access from
  other devices is on, that **Devices** does not say Windows Firewall is in the way, and
  that the code is less than five minutes old.

Report a problem at <https://github.com/mikelor/NeonSift/issues>. Leave out photos and
folder names you would not want public.
