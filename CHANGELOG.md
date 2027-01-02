# Changelog

## [1.13.0](https://github.com/bhagavan44/RepoLark/compare/v1.12.0...v1.13.0) (2027-01-02)


### Features

* create a branch from any branch or tag in the row menu ([#187](https://github.com/bhagavan44/RepoLark/issues/187)) ([6d45ba7](https://github.com/bhagavan44/RepoLark/commit/6d45ba729e847b01165e159c1e2cdad8ca5093f02f22a5335a243d8ccf8c2a1e))

## [1.12.0](https://github.com/bhagavan44/RepoLark/compare/v1.11.0...v1.12.0) (2027-01-01)


### Features

* add fetch all to the Release flow page ([#182](https://github.com/bhagavan44/RepoLark/issues/182)) ([eec0142](https://github.com/bhagavan44/RepoLark/commit/eec0142606365db48cc6556f9c5046422a59418143ef73703cf164f5b7665c2a))
* confirm branch deletion in a simple dialog ([#183](https://github.com/bhagavan44/RepoLark/issues/183)) ([6ce497d](https://github.com/bhagavan44/RepoLark/commit/6ce497d0a6ecb3716060862d8954643c9cf7a8e4cdde158da2a2cdfc11b0b95f))


### Bug Fixes

* compact local branch rows and hide worktrees when there are none ([#186](https://github.com/bhagavan44/RepoLark/issues/186)) ([841c72f](https://github.com/bhagavan44/RepoLark/commit/841c72fd63062c9d71e5e7f13d0511b1c49397e66fcbcb9f2e2cce626a08f896))

## [1.11.0](https://github.com/bhagavan44/RepoLark/compare/v1.10.0...v1.11.0) (2026-12-31)


### Features

* run pull and push directly from repository tabs and show progress ([#175](https://github.com/bhagavan44/RepoLark/issues/175)) ([c8c64ea](https://github.com/bhagavan44/RepoLark/commit/c8c64eaef69a538b8302ae81cdd286e5bb8bb8ed75e1616f8e1917d9b5dcde60))

## [1.10.0](https://github.com/bhagavan44/RepoLark/compare/v1.9.1...v1.10.0) (2026-12-30)


### Features

* allow reviewed deletion of local branches with missing upstreams ([#161](https://github.com/bhagavan44/RepoLark/issues/161)) ([81f87ba](https://github.com/bhagavan44/RepoLark/commit/81f87ba28e5ed66cdf5617b442cc28c3689c5d8eaab0b85163cc8b219c7443ae))
* open the active worktree in VS Code ([#162](https://github.com/bhagavan44/RepoLark/issues/162)) ([2018732](https://github.com/bhagavan44/RepoLark/commit/20187327dca98120ffeb5ad2e335a5176bf7cd56e6fbc14ae9081d42f4d88fa5))
* show one release workflow at a time and fetch individual repositories ([#163](https://github.com/bhagavan44/RepoLark/issues/163)) ([3d789b1](https://github.com/bhagavan44/RepoLark/commit/3d789b1e0eb707987af60e46354d60a1a25c24c5482ab75dc8cc309f3fe353b4))

## [1.9.1](https://github.com/bhagavan44/RepoLark/compare/v1.9.0...v1.9.1) (2026-12-30)


### Documentation

* split the user guide out of the README ([#167](https://github.com/bhagavan44/RepoLark/issues/167)) ([5c3a838](https://github.com/bhagavan44/RepoLark/commit/5c3a83833e9cfbf0171658b644b8e6fee55ef4fccbedecb6bf033cc2ba862761))

## [1.9.0](https://github.com/bhagavan44/RepoLark/compare/v1.8.0...v1.9.0) (2026-12-29)


### Features

* add Arm64 packages and publish each platform on its own ([#164](https://github.com/bhagavan44/RepoLark/issues/164)) ([d95c9f3](https://github.com/bhagavan44/RepoLark/commit/d95c9f341a50b8a4f372c7fc6bd340784088a640e9eb751f12ed0542cf41cc86))

## [1.8.0](https://github.com/bhagavan44/RepoLark/compare/v1.7.0...v1.8.0) (2026-12-29)


### Features

* let users rename repositories in RepoLark ([#157](https://github.com/bhagavan44/RepoLark/issues/157)) ([fdc1455](https://github.com/bhagavan44/RepoLark/commit/fdc1455f9c66c261ef5aa036acd66a0c77ec5e1f11e644afa236289f8146d486))
* organize branches and worktrees as trees and move remotes to a tab ([#158](https://github.com/bhagavan44/RepoLark/issues/158)) ([48abd00](https://github.com/bhagavan44/RepoLark/commit/48abd00da32a69839936ef7e4d24ee7ab2f50057a5560f5f7a7cd6ef4b3bded8))


### Performance

* reuse isolated Git test fixtures and report test timings ([#156](https://github.com/bhagavan44/RepoLark/issues/156)) ([644926b](https://github.com/bhagavan44/RepoLark/commit/644926bf9d917d052f2f5cbf36f69cfa2b91a26db695fcf3624da0e5c3fe466a))

## [1.7.0](https://github.com/bhagavan44/RepoLark/compare/v1.6.0...v1.7.0) (2026-12-27)


### Features

* add a Windows installer and test package upgrades ([fc2a559](https://github.com/bhagavan44/RepoLark/commit/fc2a559105b570153d7b2795d9b1b96b6114deeb1ed9bd560ac6d68074d04afa))
* connect Azure DevOps and create pull requests ([5f051b2](https://github.com/bhagavan44/RepoLark/commit/5f051b2e0e17d0ab5358aa2b86879ef17f18222413cc89b506f4f1dfb314e354))
* connect GitHub and create pull requests ([78aad8c](https://github.com/bhagavan44/RepoLark/commit/78aad8cf176a24e715f0b1d309a5d0bb79e2f587d720513fcd5ffce9c0450728))
* review and fetch selected repositories ([a9eb57d](https://github.com/bhagavan44/RepoLark/commit/a9eb57d39b7508bfc2456763ab3c9e8c9bd43c2d74b408adf99c73bb9e4d6085))


### Bug Fixes

* find worktrees under /tmp and /var on macOS ([1aa949f](https://github.com/bhagavan44/RepoLark/commit/1aa949f907847962c3bb1b15dea410d7dabb8da0ce697f63a67f1be82b8019d3))
* find worktrees under /tmp and /var on macOS ([833e376](https://github.com/bhagavan44/RepoLark/commit/833e37639afdffe99d70c2a8c978cacff3bcf9fbb29e9d528612f97e9c654bf8))
* make the joined features work together ([9384db8](https://github.com/bhagavan44/RepoLark/commit/9384db817d6ef626e4977ff761d604df29b2b599f2f4a47aa82cebd9385e831b))


### Documentation

* remove the doubled blank lines in the README ([edda1a9](https://github.com/bhagavan44/RepoLark/commit/edda1a97ecc6abdf035c6de15908c10e1d01f40300f07d974a70635259bbc80e))

## [1.6.0](https://github.com/bhagavan44/RepoLark/compare/v1.5.0...v1.6.0) (2026-12-26)


### Features

* add and remove linked worktrees ([1453253](https://github.com/bhagavan44/RepoLark/commit/14532532ac340e91b92cdc3f1ca2017acf686709b601f6cf3d76e35e796c0fb7))
* audit accessibility and performance, and fix what it finds ([b94800d](https://github.com/bhagavan44/RepoLark/commit/b94800d6c838581304723c7653951cd3676382399357a6000e3ddbbf10e7699c))
* compare images and explain Git LFS files ([501cb3b](https://github.com/bhagavan44/RepoLark/commit/501cb3b21eb65355c4c545cd3a275b6aac86f509614d9cd1623bc3c6a44e3733))
* manage branches, tags and remotes, merge, recover, amend, stash and reset ([68a252e](https://github.com/bhagavan44/RepoLark/commit/68a252e64ccf86c8fdd3c0e596fc213c03d3173d165b0bdf63c2f751112f5cdd))
* reorder and combine local commits ([e75b752](https://github.com/bhagavan44/RepoLark/commit/e75b752e39038a07cb9123816754749b36fd6ad527f1cc7565c9b97534335293))
* resolve text conflicts in a three-way view ([52c803b](https://github.com/bhagavan44/RepoLark/commit/52c803bb1e2bf17c91ed71c67d6a404858c601472c60b6c7e07c728d4d6bb901))
* review and update chosen submodules ([d85516d](https://github.com/bhagavan44/RepoLark/commit/d85516d3afb9750f5ea8f0bfac59f20262a158ae630c3970a3dba188e37c0c25))
* verify database upgrades and recovery after crashes ([6c619b9](https://github.com/bhagavan44/RepoLark/commit/6c619b9537f7907d57d76a590daa721f4d47c802eac8b8c6c9994b34946905a0))


### Bug Fixes

* delete the temporary merge repository on Windows ([bf6b6ff](https://github.com/bhagavan44/RepoLark/commit/bf6b6ff1bc17aab835e54037f39f1614c4b312f5a2e4378de9cf05a72e42c78c))
* resolve relative submodule addresses from a Windows folder written with backslashes ([f15108a](https://github.com/bhagavan44/RepoLark/commit/f15108a1a3a0d3f8045ef6d11549222cc080986c3e70d95394a3b6fc65b817b7))
* show the whole text of a shortened quick jump result ([4dcd1ae](https://github.com/bhagavan44/RepoLark/commit/4dcd1aec41003268328021f8aad54385d28987ef3784fe72825e8253479f5b7e))


### Documentation

* keep AI attribution out of commits and pull requests ([#148](https://github.com/bhagavan44/RepoLark/issues/148)) ([7583a5e](https://github.com/bhagavan44/RepoLark/commit/7583a5e1b6ed5ac123b196381ada4e4976c1e7997cf540d760979e927e12a508))

## [1.5.0](https://github.com/bhagavan44/RepoLark/compare/v1.4.0...v1.5.0) (2026-12-26)


### Features

* create and check out branches from history, tags and remotes ([#137](https://github.com/bhagavan44/RepoLark/issues/137)) ([c0dfafc](https://github.com/bhagavan44/RepoLark/commit/c0dfafcdc9406f91c14c29e9c0eee50b1abe203594dda64a6d4c005ca41d7986))
* fetch a chosen remote and review incoming commits before pulling ([#141](https://github.com/bhagavan44/RepoLark/issues/141)) ([f4f054f](https://github.com/bhagavan44/RepoLark/commit/f4f054f7e6ca6d2c3df61105d61ef2eb5808476c0e0ed0b4aa0bb04e7116465a))
* open files, repositories and remote pages in desktop tools ([#114](https://github.com/bhagavan44/RepoLark/issues/114)) ([b644715](https://github.com/bhagavan44/RepoLark/commit/b644715273c2f96e6af7fe4d796785fb07c78722adfe3d18874a0d681761ec35))
* preview pushes, discard unstaged work, choose merge parents and retry fetches ([#109](https://github.com/bhagavan44/RepoLark/issues/109)) ([e2f5cb5](https://github.com/bhagavan44/RepoLark/commit/e2f5cb5d1c9a6daebebb9cbbd4b049a15159a188968abefc42452b0cd4c928aa))
* refresh inactive repositories in turn and pause while minimized ([#110](https://github.com/bhagavan44/RepoLark/issues/110)) ([b2842ee](https://github.com/bhagavan44/RepoLark/commit/b2842eeedb3baea5a31a34aa648c3016d9630409b799750079ae3ae0bcb43f8b))
* search the whole history and follow a file through renames ([#116](https://github.com/bhagavan44/RepoLark/issues/116)) ([58c288b](https://github.com/bhagavan44/RepoLark/commit/58c288b878fdbaa9f1df71db95b168a7d7a9baf93817a527d80ceea63234faea))
* show diffs side by side ([#112](https://github.com/bhagavan44/RepoLark/issues/112)) ([339e257](https://github.com/bhagavan44/RepoLark/commit/339e257874ba974725f8b037f882845a7569584131ff6dba6ef8024cf59aa4ed))
* show who last changed each line of a file ([#118](https://github.com/bhagavan44/RepoLark/issues/118)) ([79be036](https://github.com/bhagavan44/RepoLark/commit/79be036ab2b890e7a57806c226fab51ce34dbd4c90cbbdb8f96a4ef496396864))

## [1.4.0](https://github.com/bhagavan44/RepoLark/compare/v1.3.0...v1.4.0) (2026-12-24)


### Features

* build macOS disk images and a Debian package ([#104](https://github.com/bhagavan44/RepoLark/issues/104)) ([e318bbc](https://github.com/bhagavan44/RepoLark/commit/e318bbc8b94b6d7af7bb1df6832faf7d12aaaf8422f0239bc9863f04b98401e9)), refs [#35](https://github.com/bhagavan44/RepoLark/issues/35)
* create a repository in an empty folder ([#102](https://github.com/bhagavan44/RepoLark/issues/102)) ([6fd1f10](https://github.com/bhagavan44/RepoLark/commit/6fd1f106d0cdc4b75906fa4dfe49143fc590cb1ee5d10e6f3e7b327c2b009d6e)), refs [#26](https://github.com/bhagavan44/RepoLark/issues/26)
* detect interrupted Git operations and refuse incompatible writes ([#103](https://github.com/bhagavan44/RepoLark/issues/103)) ([0f8eb7e](https://github.com/bhagavan44/RepoLark/commit/0f8eb7e4b8475721998ef5ef02ac9e3583c3432932fd49b2597949677fbf8584))
* group repositories, filter by state and locate missing ones ([#101](https://github.com/bhagavan44/RepoLark/issues/101)) ([51124e9](https://github.com/bhagavan44/RepoLark/commit/51124e9ca93438e91f34f0c81507be47f00d7ad61229b21909c8e95c6b19134a))


### Documentation

* restore the Git lookup and verification notes in the README ([#108](https://github.com/bhagavan44/RepoLark/issues/108)) ([7b25d41](https://github.com/bhagavan44/RepoLark/commit/7b25d411302a8f92931dfb6e9741f8a1e36a85742d7fd31570ce34ae7d530424))

## [1.3.0](https://github.com/bhagavan44/RepoLark/compare/v1.2.1...v1.3.0) (2026-12-24)


### Features

* coordinate repository reads and linked worktree writes ([#95](https://github.com/bhagavan44/RepoLark/issues/95)) ([b2ec576](https://github.com/bhagavan44/RepoLark/commit/b2ec576e35fd0b873a6027388ba6deab15039bfd474edc3b74b82660b0bfcd50))


### Bug Fixes

* verify desktop Git capabilities and approved worktree paths ([#94](https://github.com/bhagavan44/RepoLark/issues/94)) ([38cdfe2](https://github.com/bhagavan44/RepoLark/commit/38cdfe2f424959ad3b7bddd77c5353a031d0c89d8b6c050c721e220b3899f9d2))

## [1.2.1](https://github.com/bhagavan44/RepoLark/compare/v1.2.0...v1.2.1) (2026-12-23)


### Bug Fixes

* **release:** attach portable archives and checksums to GitHub releases ([#91](https://github.com/bhagavan44/RepoLark/issues/91)) ([6012d77](https://github.com/bhagavan44/RepoLark/commit/6012d77cd2f01f0f7526e09a042f229f4253cb78ec50af5ebf0d6cce5cb00a0d))

## [1.2.0](https://github.com/bhagavan44/RepoLark/compare/v1.1.0...v1.2.0) (2026-12-23)


### Features

* ask for trust again when a repository leads elsewhere ([#84](https://github.com/bhagavan44/RepoLark/issues/84)) ([1408322](https://github.com/bhagavan44/RepoLark/commit/140832253f2d26435909116941f1801c1b56444c0d8f5c5bd78031db2d540c69)), refs [#19](https://github.com/bhagavan44/RepoLark/issues/19)


### Bug Fixes

* **ui:** distinguish duplicate repositories and navigate Home with arrow keys ([#87](https://github.com/bhagavan44/RepoLark/issues/87)) ([453c536](https://github.com/bhagavan44/RepoLark/commit/453c536461f1069c7bc8ddaeb05278fb133c9c41e9c1932e1c821958e780b2b8))
* **ui:** improve resting text field contrast in both themes ([#88](https://github.com/bhagavan44/RepoLark/issues/88)) ([a5fcfa4](https://github.com/bhagavan44/RepoLark/commit/a5fcfa4bde2e456ef989938a8fb0aba37ab14675358f30c341d03d402bf56d5a)), refs [#67](https://github.com/bhagavan44/RepoLark/issues/67)
* **ui:** validate the commit destination before enabling commits ([#86](https://github.com/bhagavan44/RepoLark/issues/86)) ([be7207e](https://github.com/bhagavan44/RepoLark/commit/be7207e69655e5e8546679feeee656a43957f4a8944089d74cd21288204c88db)), refs [#64](https://github.com/bhagavan44/RepoLark/issues/64)


### Performance

* **ui:** virtualize the repository sidebar and stash rows ([#89](https://github.com/bhagavan44/RepoLark/issues/89)) ([d70764f](https://github.com/bhagavan44/RepoLark/commit/d70764fb2e1894bb59d7a60cfd6236dfaf53d76a354552b89a2d57d5e770217b))

## [1.1.0](https://github.com/bhagavan44/RepoLark/compare/v1.0.0...v1.1.0) (2026-12-23)


### Features

* add commit types, commit and push, and undo commit ([7e1edad](https://github.com/bhagavan44/RepoLark/commit/7e1edadb1e9942c4c815132e030392365171e4f90022704b3e2505f62156f0fe))
* add fetch, fast-forward pull, push, clone and the bulk pull rule ([8479a2c](https://github.com/bhagavan44/RepoLark/commit/8479a2c72213faa59960db73f8a089f24e7c617169ab9b7e3461b65c1c063f69))
* add the workflow model, its file, and import and export ([d72a5d7](https://github.com/bhagavan44/RepoLark/commit/d72a5d7b162055b428430bc630f70b1bdf0ce94129fb3b91cc6ef089d6e9586d))
* compare and switch local branches, and delete merged ones with undo ([cf3a915](https://github.com/bhagavan44/RepoLark/commit/cf3a915fc359528a6373a1dd617292f2fa9d161068823a5cf3b5b86860d1a0ce))
* count what waits at each stage and since the last release ([08dfa25](https://github.com/bhagavan44/RepoLark/commit/08dfa25e6706ec151f474abb38d4531c34f51dcec60abcd0cd87671d40a79a3d))
* **desktop:** add fetch and sync to the workspace, group the sidebar and watch for changes ([f9818d3](https://github.com/bhagavan44/RepoLark/commit/f9818d34db46132d270084f3c3ff90cd79b343a11cb2963bf6ef62b5efbe72b6))
* **desktop:** add filters, bulk fetch and pull, clone and sign-in check to the repository list ([5b4fce4](https://github.com/bhagavan44/RepoLark/commit/5b4fce48420a559be46c786f01f112e2cb67b298d25309e6450814aacd092a14))
* **desktop:** add Git identity, signing, program and host settings ([56cd78e](https://github.com/bhagavan44/RepoLark/commit/56cd78e272aa090c9cc254b080b6cbe6301ef0fbf55cf04e2a9f9b163dffb4b6))
* **desktop:** add the settings screen ([205857b](https://github.com/bhagavan44/RepoLark/commit/205857b20cb6ac46cd6b0dffcf404cf45883af53ccf7b88ee674c42c83c18f05))
* **desktop:** add trusted repository folders and scanning ([65acbd0](https://github.com/bhagavan44/RepoLark/commit/65acbd0034aa6bfec0697051abe7526144ee54a93abd0cea587f2a592118a37b))
* discard files and hunks, with a saved copy and undo ([f7b49ce](https://github.com/bhagavan44/RepoLark/commit/f7b49ce68caa04fb04ffd839c8ce5960c89bfe5090969a991eaf862070bd05f6))
* flag changes that the first stage lacks, and bring them back ([8ce951f](https://github.com/bhagavan44/RepoLark/commit/8ce951fd7191ca9f5cb5c17396a9345260c10ff660aed1c358741a163e0e7dae))
* keep preferences in their own settings file ([8c23175](https://github.com/bhagavan44/RepoLark/commit/8c23175604a539c3f39a775908233e6e77c68eeca97c65bcbdddb186a401932e))
* resolve conflicts, and pull diverged branches by merge or rebase ([def0d5a](https://github.com/bhagavan44/RepoLark/commit/def0d5aef00686074769008330f5ba8792aa0bbeb95b5c82134e627c714b12c8))
* set up workflows, and guard their protected branches ([2f9e59d](https://github.com/bhagavan44/RepoLark/commit/2f9e59d0be909c8e8c5b565464b83e95722a6018b99b3eb2e776818a6deaccd9))
* show changes in one list and stage single hunks ([05b83e3](https://github.com/bhagavan44/RepoLark/commit/05b83e3687fa6c155fc0e48deb6703c6017a625dfbd5a73720f397d31f684f2c))
* show commit details beside history, with copy hash, cherry-pick and revert ([2b30875](https://github.com/bhagavan44/RepoLark/commit/2b3087593fb5ffd9382700ff7fc3a3dca4fb832b7f136ee2b4abdf7f6c758d1f))
* show remote and hooks before trusting, and three first-launch choices ([d3003fc](https://github.com/bhagavan44/RepoLark/commit/d3003fc5dc3ef4191c3b2fec6be4916c580d400c92384c11148f3217dfb9c1a9))
* show what waits to be released, and move it on ([f00ccb6](https://github.com/bhagavan44/RepoLark/commit/f00ccb650a07bab72d77061c60b3a20db50a20921853ea7153abe7bdb474ada0))
* show why a push was refused, and pull or replace from there ([4c45e02](https://github.com/bhagavan44/RepoLark/commit/4c45e02361e5ef8dc856f9db95d56f2ecb56ccc31fef50fd5e98108eb39499c5))


### Bug Fixes

* clean temporary merge worktrees reliably ([f7c8a17](https://github.com/bhagavan44/RepoLark/commit/f7c8a175cb232a5403ee7b69205bcfbe3855345e8d61ec4e6de7554f80005549))
* **desktop:** do not reload a second time after RepoLark's own fetch or push ([14346c8](https://github.com/bhagavan44/RepoLark/commit/14346c8ea60305ad1b63bf842e44b06a15e0707dd636367044ffbb1ef084cb87))
* normalize macOS scanner paths ([4273431](https://github.com/bhagavan44/RepoLark/commit/4273431193bd71d7432b435456e8ecae0970418cf5b0ad31a0fbda69ada882c5))
* remove temporary worktrees recursively ([e8e9461](https://github.com/bhagavan44/RepoLark/commit/e8e946191a8a8adbb90104cffcb0e9dbdf53c196b0bd4a026cf5fede92d329e8))
* stabilize integration tests across platforms ([6fadc37](https://github.com/bhagavan44/RepoLark/commit/6fadc3718a3cb3df062f1a4289ea61ad4cec390ffdceedf4566ef64e09dfef61))


### Documentation

* add the v2 UI spec and refactor plan ([fd54b47](https://github.com/bhagavan44/RepoLark/commit/fd54b47eacee850da059ba882155cbf6aa4e3018edf72f8158c09b4f0628888a))

## 1.0.0 (2026-12-22)


### Features

* compare changed files between two history commits ([668e4f2](https://github.com/bhagavan44/RepoLark/commit/668e4f2e532e354f52790076dbecd6e4f6563c0970487d35e9ae2480a4cdd7cd))
* compare commits and preview unified diffs ([f9fc122](https://github.com/bhagavan44/RepoLark/commit/f9fc122613a4846762144bfd89e2bdd5ece62750a88996e2be20d81c80bede50))
* **desktop:** adapt file lists and diff views to window width ([456e287](https://github.com/bhagavan44/RepoLark/commit/456e287e4af842f8393db3959e999f163decd7f253b9e87ae42da1ca065293c9))
* **desktop:** add design tokens, bundled fonts and a remembered theme ([2e14a44](https://github.com/bhagavan44/RepoLark/commit/2e14a44d432be20e59307a6fbcf6d14d3a5639f038ac41d65b25ec26e276cc57))
* **desktop:** add RepoLark logo and app icon ([4107bd6](https://github.com/bhagavan44/RepoLark/commit/4107bd684a474169107c4812646b78f881fd11fb4116072c05761aedf17f83cc))
* **desktop:** add repository sidebar with search and filters ([4ef7024](https://github.com/bhagavan44/RepoLark/commit/4ef702455ce31dd6c05df94995b343c7040bc7cda0352943829107cefdab6d4b))
* **desktop:** add repository tabs, home tab and tab restore ([ae18746](https://github.com/bhagavan44/RepoLark/commit/ae18746806f04d710bcc330382d4c803ca7428b201ecc88950541399bf239f20))
* **desktop:** add sidebar, staged and unstaged lists and commit panel layout ([d57f502](https://github.com/bhagavan44/RepoLark/commit/d57f50242b7b1c0d371deaa85c283abc7cfdf573c155bc5089f39e9c78a5d1b5))
* **desktop:** add the custom title bar, quick jump and app menu ([5eb2bdd](https://github.com/bhagavan44/RepoLark/commit/5eb2bdd6b1992fd0a8a8c3866daa4bca129c75021b13e09bf2bb2e776b0de838))
* **desktop:** add the custom title bar, quick jump and app menu ([f2cd4bc](https://github.com/bhagavan44/RepoLark/commit/f2cd4bc6409e38d4e9f1488e363447f50a62168c905b76c7bda90fb9471a7bfd))
* **desktop:** add the redesigned workspace shell, theme and navigation ([2020713](https://github.com/bhagavan44/RepoLark/commit/20207139c41b91414254f13ad0a914afd4231c235ca5fd5e8c823911d2ed746f))
* **desktop:** add the status bar and show errors inline ([3e781be](https://github.com/bhagavan44/RepoLark/commit/3e781bebd4c5c17ba435888411997aec9973634306832b7a0651a19237fef3ac))
* **desktop:** add the status bar and show errors inline ([b699db5](https://github.com/bhagavan44/RepoLark/commit/b699db5d31d91f0046421f8d9481578aee1a05a9345bd8824cf183db678ad621))
* **desktop:** add workspace header, view switcher, branches and stashes views ([7f420ff](https://github.com/bhagavan44/RepoLark/commit/7f420ff5696ad874dbf48945399274f683d6b85c7d5ec12db63d96e537afa17d))
* **desktop:** group branches and list changed files as a tree ([b5e7ff9](https://github.com/bhagavan44/RepoLark/commit/b5e7ff940cb364581b571aca72e04be408dd2c04df8dc06ad9bc6e93c24bd81a))
* **desktop:** group local branches in the ref tree ([2accc0f](https://github.com/bhagavan44/RepoLark/commit/2accc0ff593ad6affd78f53e9180c167a74870bd79b17a0304527dacb8dfd1f5))
* **desktop:** improve layout, trust and refresh messaging ([7bb4f7f](https://github.com/bhagavan44/RepoLark/commit/7bb4f7ff8a0744579f7cd8a54ac46579b17f7edb6db1328d46656257aa4809c3))
* **desktop:** list changed files as a tree and tighten file rows ([6de99a6](https://github.com/bhagavan44/RepoLark/commit/6de99a603a1312808a4531c23e03df8eb9480704623d03c87f211ddeb40616b5))
* **desktop:** make working changes easier to scan ([10c9b8c](https://github.com/bhagavan44/RepoLark/commit/10c9b8c8a816bde42c0f46a209a2be6a9e9dc7ce2a8772f25a0b21cbcd8b2598))
* **desktop:** redesign the all repositories view ([d96efb5](https://github.com/bhagavan44/RepoLark/commit/d96efb511acbf63a3985d27daf2e972725d6c7a3277e60e29833ccf628c76760))
* **desktop:** redesign the all repositories view ([50b7ab3](https://github.com/bhagavan44/RepoLark/commit/50b7ab3e9b643d93cf6418dd03dc67619ee57ec24e937cb31b4756f914bc7072))
* **desktop:** redesign the changes view, commit box and diff ([f6417fb](https://github.com/bhagavan44/RepoLark/commit/f6417fb93c8a0f7c32d99dc066149c1c0b0bb9503e98a8c2366ff949de93d406))
* **desktop:** redesign the changes view, commit box and diff ([6694192](https://github.com/bhagavan44/RepoLark/commit/669419210e0d5aa1697b67cd65960e2082c7a0be201b23dccd99ab9a69f18c6e))
* **desktop:** redesign the history view and commit details ([f59c5af](https://github.com/bhagavan44/RepoLark/commit/f59c5af65818858ab8ac32bddff6570acde6c9a0153d5fe27c2f5d2882f426b4))
* **desktop:** redesign the history view and commit details ([5fc22f3](https://github.com/bhagavan44/RepoLark/commit/5fc22f3538212a02f8aacf5b14128ec5941c11029390abd5176e8307d96bad5b))
* **desktop:** restyle controls and icons to the new design ([1ccf6f4](https://github.com/bhagavan44/RepoLark/commit/1ccf6f4c663d990d2dd32d68f439fcfe025740639ad1854e775167bc8dab3e1e))
* **desktop:** stage, unstage and commit from the Changes view ([a036e1e](https://github.com/bhagavan44/RepoLark/commit/a036e1eb55c3bc652d1619cc65f8baac08140bca6f95efece623ac0815a79eea))
* filter commit files by path and change type ([cf7883a](https://github.com/bhagavan44/RepoLark/commit/cf7883a7534f1d0ea66158616b3208407c54c51e5d0cf9714f5dffdd327275bb))
* filter loaded history by merge status ([1f1ad29](https://github.com/bhagavan44/RepoLark/commit/1f1ad2945ebda080a2d71a5c41232d9e753e6cade1bc5c3d0bb9358b2466fbb2))
* filter working changes by path and status ([33f3996](https://github.com/bhagavan44/RepoLark/commit/33f39961f8dd92001ae746612fcca3dfaf7dbc8ef2bb65a6cadc3d7c8176fc61))
* inspect commit details and changed files from history ([7d66b93](https://github.com/bhagavan44/RepoLark/commit/7d66b93297616150d0c7a0144c80366e98ce20ab0e4805b9fa9cdd47d0b91f43))
* inspect trusted Git working trees in light and dark modes ([72ded07](https://github.com/bhagavan44/RepoLark/commit/72ded072477b77781f9af65edd25ba7eb46dc61bb54ad476c3d36bcf9c480ef5))
* navigate between hunks in unified diffs ([c9419f4](https://github.com/bhagavan44/RepoLark/commit/c9419f48afa80b91f6960a13d84c6d5aaa23c007804482f80bda981f229123ea))
* preview unified file diffs in commit history and comparisons ([49aeef4](https://github.com/bhagavan44/RepoLark/commit/49aeef479865430e46365816a391f5a87fa7999b9d9095059bd93afd63dd3c8e))
* remember trusted repositories and read sync, remote and commit times ([f089220](https://github.com/bhagavan44/RepoLark/commit/f089220e01e348e26f8096086fc9568018dcfca19a35c6eaeb2d18dec520b091))
* search loaded commits by subject, author, ID and ref ([153baac](https://github.com/bhagavan44/RepoLark/commit/153baacb7cd5bd95c6201aadecf919d24d1869e5fd2fd9c0e755ebf0e9108e20))
* show added and removed line counts in unified diffs ([1609b73](https://github.com/bhagavan44/RepoLark/commit/1609b7374395a691131a4b6313cd1a0275e185a74dcfb9ec7000ab67a058fe79))
* show branch and tag labels in commit history and details ([ab889c3](https://github.com/bhagavan44/RepoLark/commit/ab889c3091300508fc051f91deb9d06ea3efeb799726d4ebafb9814a36b2801d))
* show Git's message with errors ([14b955a](https://github.com/bhagavan44/RepoLark/commit/14b955acc32e7a59371c34079367301f61801613664ab5f0e3cb91e0f96e1827))
* show Git's message with errors ([20fad58](https://github.com/bhagavan44/RepoLark/commit/20fad581841c77ca7615229886101f3ec1d632fb869c75eab6e192dded29bd51))
* show old and new line numbers in unified diffs ([ac76807](https://github.com/bhagavan44/RepoLark/commit/ac76807bf7cde402e2d28f8d53cfe2f6a2e202f94db4f6edb8222a4c0d1063e2))
* show paged commit history with virtualized graph lanes ([3a2f0a8](https://github.com/bhagavan44/RepoLark/commit/3a2f0a822329139e5d028ecf14e2e7634abd9ae8ca97e0d829b4b5f506a1330f))
* show the content of new files in the diff ([924bb39](https://github.com/bhagavan44/RepoLark/commit/924bb39864f4a00091e9da4c9c9f2362557e4399487cb0a024f8d75e2c28b611))
* stage, unstage and commit from the Changes view ([e3bc072](https://github.com/bhagavan44/RepoLark/commit/e3bc0723b67884c52810ea9dbe405834cd5954d84d4b15e0303a199f0a9a4c08))
* stage, unstage and commit through Git ([902682f](https://github.com/bhagavan44/RepoLark/commit/902682fa734c9041ef0f7c2ff751714eb3d16ed45eb480e8751bf356a0a803f8))


### Bug Fixes

* **desktop:** clarify repository trust, history filters and refresh errors ([f344f94](https://github.com/bhagavan44/RepoLark/commit/f344f94a6506c4217bf90cb3559f4b6489ac6f7b41087c91b168288ef8698bd2))
* **desktop:** clear filters with Esc and name list rows ([699d942](https://github.com/bhagavan44/RepoLark/commit/699d942ea967a5da686aae1b69d44d4017a99ed5a50ba057bdafca0c52bff4e4))
* **desktop:** clear filters with Esc, name list rows and update design docs ([e72b90c](https://github.com/bhagavan44/RepoLark/commit/e72b90c72c8f48285b9f5b08f358db407afdbddbe3c6508489af2f87494e061a))
* **desktop:** clear the open diff on refresh ([2699a5d](https://github.com/bhagavan44/RepoLark/commit/2699a5d446a882813f4bdc5260f13c9f49ca5649e2fd5c4d6eee7deba42dce0b))
* **desktop:** make more room for files and history in short windows ([f114245](https://github.com/bhagavan44/RepoLark/commit/f114245281e8b894ec2865b674f090e49587f9e83c82ebecfd224514ad41eb63))


### Refactoring

* **desktop:** split the main window into workspace views ([c2362ef](https://github.com/bhagavan44/RepoLark/commit/c2362efd8832e70c4a33d3b81db0ddba74b0f0e76e09f09772b9601c5d3a529b))


### Documentation

* add cross-platform development plan for RepoLark ([d8adbc0](https://github.com/bhagavan44/RepoLark/commit/d8adbc0d71863cc25232ded0c94dafb3b5c0e5d4710db8ed83ac324fedc6fa55))
* add UI spec and redesign plan ([3ebbb82](https://github.com/bhagavan44/RepoLark/commit/3ebbb82e3d54cf83514557663d998c60af9da1ecc796dc9d4d9f9b1d4df52afe))
* capture RepoLark product and design guidance ([a5eaa5f](https://github.com/bhagavan44/RepoLark/commit/a5eaa5fbdfe2067239676b82982b20d9cf8b33e31bead29cb8648b70b9689847))
* note unavailable actions and the minimum Git version ([74cfe31](https://github.com/bhagavan44/RepoLark/commit/74cfe311f4ee0522dd748d674b632bba6427a78836c1c02d5b46086c0846c401))
* plan showing Git's message with errors ([c3c44de](https://github.com/bhagavan44/RepoLark/commit/c3c44ded21e64be0240c190ccc12f3f0213073c1f5a3f5e1fc366855cf363502))

## Changelog

Release Please maintains this file from conventional commits.
