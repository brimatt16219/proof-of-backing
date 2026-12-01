# What PoB does not catch

- **A dishonest or stolen bank key.** PoB moves trust from the fintech to the bank. It does not remove it. Banks should keep keys in HSMs and publish rotations.
- **Customers who never check.** An omission is caught only by a customer who verifies. See the [detection odds](detection.md).
- **Money that is pledged.** A bank balance shows that money is recorded, not that it is free.
- **Collusion between a fintech and a quorum of witnesses.** Use the chain, or several independent witnesses.
- **Coarse totals.** Siblings in a proof reveal sums of parts of the tree, though no customer.
- **Problems within a day.** PoB looks at the end of the day. A hole that is filled before the cutoff is not seen.
- **False items within the limit.** Items are disclosed and limited, but PoB cannot tell whether one is true.
- **A lying page.** A page or app that the fintech serves can show anything. Use another verifier if you do not trust it.
- **Legal questions.** PoB produces evidence. It is not legal advice, an audit opinion or a claim of compliance.
