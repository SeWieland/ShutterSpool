---
title: Connect the first camera to your workspace
description: Sign in to your existing workspace as its Owner or an Administrator. You can use your demo workspace to connect a camera and see its first JPEG in Gallery.
---

## Create a Source for the camera

1. Open **Sources → New Source**. Under **General**, give it a name you will recognize. Set **Curation policy** to **Manual** so you can choose later which photographs to release.
2. In **Security**, select **FTPS — recommended**. If it is unavailable, ask the installation operator whether standard FTPS is enabled.
3. In **Connection**, leave **Username** blank to generate one and keep **Password** set to **Generate for me**. Choose **Create Source**.
4. Choose **Copy password** and save it privately before hiding it or leaving the Source. ShutterSpool shows the generated password once. In **Connection**, copy the assigned **Username**, **Hostname** and **Control port** for the camera.

## Send one JPEG

Use the new Source credentials to [set up FTPS on the camera and send one selected JPEG](../use/camera.md#send-a-test-photograph). If the camera needs a CA root, get it from the Source’s **Security → Download CA root**.

Open **Gallery → Photos** in the same workspace and check the photograph’s filename against the one on the camera. Owners and Administrators can see it before release, even with no delivery destination. If it is missing, check **Sources → General** for **Ingress enabled** and recheck the connection settings on the camera.

To keep the JPEG on your phone, [download it from Gallery](../use/index.md#download-the-jpeg-on-your-phone). To send future originals to another folder, [set up a destination](./delivery.md) before release.


## Choose when photographs release

In **Sources**, open the Source’s **General** settings. **Manual** lets the photographer rate and tag a new shot before choosing **Release now**. **Immediate** releases automatically, so configure its destination and rules before sending the shot. **Delay** gives a new shot a curation window. Changing the Source policy affects new Captures. Existing ones keep their release policy.

To group new shots by shoot, [choose an incoming Collection for the Source](./collections.md#prepare-a-collection-before-shooting).
