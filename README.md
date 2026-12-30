# Moon TTS -- Local multi-language real-time speech synthesis 
---
This is the 7th rewrite of the Moon TTS project, this time in C#.

Moon TTS is a lightweight real-time Text to Speech application designed to facilitate communication through platforms that don't offer good accessibility for those without a microphone or voice.

It offers a selection of different TTS engines, ranging from a higher voice quality and heavier resource consumption to extremely light engines. Allowing Moon TTS to run on as little as 70mb of RAM.

It outputs its audio to any output device, so to be used on applications it requires a virtual cable to reroute the audio back to a mic. On Linux this is handled natively and if toggled in settings Moon TTS can create its own virtual sink without user intervention. On Windows and MacOS this is not possible, which means a 3rd party virtual cable is required.

## Features:
---

- ### Fully Offline
	Moon TTS does **NOT** use cloud services for its speech synthesis. All of your messages are processed locally on your own pc and never leave it. It requires no account, no subscription and no sharing of any data.
	The only moment it will connect to the internet is to download the desired TTS engine and nothing else.

- #### Shortcut keybind support:
	The overlay can be called and close with a configurable keybind, by default it is "Ctrl + Alt + M". Beyond that, it supports binding an indefinite amount of phrases to custom keys, to instantly call frequent phrases without having to even open the overlay.
	This is complemented with custom profiles, allowing you to group multiple shortcuts for each use case and easily swapping them depending on your needs.

- #### Replacement dictionary:
	Is the TTS mispronouncing something? You can add custom rules to change the pronunciation of any line of text.

	E.g. Some TTS pronounce 'Usa' as 'yoo-ess-AY', but you can change that to 'oosah' with a rule to eliminate that behavior.

	This is not limited to the correct sound, if you want the program to say 'Hotdog' every time you write 'Hi', that is possible too.

	It does **not** support phonetics as most engines don't support them. You'll have to find a combination of letters that give you your desired sound for your language.

- ####  History:
	By default the app stores your last 20 synthesis to easily replay them if needed to. 


## Installation
---

- **Windows:** Download the .exe installer from the releases tab and follow the instructions on screen. It will show a windows defender warning upon opening it for the first time. I cannot do anything about this, it either requires paying a lot of money to Microsoft or having hundreds of downloads. I understand if this may discourage anyone but I don't have the resources to fix it, for those the instructions for building from source are in the documentation.
- **Linux:** For now please build from source, I'm working on the installation script and possibly and AppImage. Sorry for the inconvenience.
- **MacOS:** Will work on the installer after the Linux one.



This is still a very early Alpha, bugs are to be expected and functionalyty might drastically change in the future.